using FF14HouseReminder.Models;

namespace FF14HouseReminder.Services;

/// <summary>
/// 数据中心：合并网站 API 与本地直报数据。
/// 同一套房：本地直报的 LastSeen 更新（或相等）时优先使用本地数据。
/// </summary>
public class DataStore
{
    private readonly object _lock = new();
    private readonly Dictionary<HouseKey, HouseSnapshot> _remote = new();
    private readonly Dictionary<HouseKey, HouseSnapshot> _local = new();

    /// <summary>数据发生变化时触发（可能来自后台线程）</summary>
    public event Action? DataUpdated;

    /// <summary>本地直报最后收到数据的时间</summary>
    public DateTimeOffset? LastLocalIngestAt { get; private set; }

    public void MergeRemote(int serverId, List<HouseEntry> entries)
    {
        lock (_lock)
        {
            // 该服旧数据中本次未出现的，说明已售出/下架，移除
            var incoming = entries.Select(e => e.Key).ToHashSet();
            foreach (var key in _remote.Keys.Where(k => k.Server == serverId && !incoming.Contains(k)).ToList())
                _remote.Remove(key);

            foreach (var entry in entries)
            {
                _remote[entry.Key] = new HouseSnapshot
                {
                    Data = entry,
                    Source = HouseDataSource.Remote,
                    FetchedAt = DateTimeOffset.Now
                };
                // 网站数据晚到（启动时、断网后）：本地早先存下的那份当场补上，不用等下次扫描或重启
                if (_local.TryGetValue(entry.Key, out var local)) Backfill(local.Data, entry);
            }
        }
        DataUpdated?.Invoke();
    }

    /// <summary>
    /// 本地直报那份缺的，从已知的补回来：
    /// - 抽签信息：整区扫描包里 State/EndTime/Participate 全是 0，只有点门牌才有
    /// - 首次出现时间：插件只能填「扫描那一刻」。没抽签信息时阶段是按它推的，
    ///   拿扫描时刻推，整服扫一遍就全被当成本轮中途才上架、显示准备中。取最早的那个
    /// </summary>
    private static void Backfill(HouseEntry entry, HouseEntry? known)
    {
        if (known == null) return;
        if (entry.State == 0 && known.State != 0)
        {
            entry.State = known.State;
            entry.EndTime = known.EndTime;
            entry.Participate = known.Participate;
            entry.Winner = known.Winner;
            entry.UpdateTime = known.UpdateTime;
        }
        if (known.FirstSeen > 0 && (entry.FirstSeen <= 0 || known.FirstSeen < entry.FirstSeen))
            entry.FirstSeen = known.FirstSeen;
    }

    public void MergeLocal(List<HouseEntry> entries)
    {
        lock (_lock)
        {
            foreach (var entry in entries)
            {
                // 忽略无效条目（如插件测试推送）
                if (entry.Server <= 0 || entry.Price <= 0 || entry.ID <= 0) continue;

                // 直接覆盖会把网站那份带阶段的数据顶掉——本地永远比远端「新」，
                // 于是桌面端反而比网页旧。上一份本地的（可能点过门牌）和网站的都查一遍：
                // 只查「较新的那份」会一直拿到本地自己，网站的首次出现时间就再也用不上
                _local.TryGetValue(entry.Key, out var prev);
                _remote.TryGetValue(entry.Key, out var remote);
                Backfill(entry, prev?.Data);
                Backfill(entry, remote?.Data);

                entry.LastSeen = DateTimeOffset.Now.ToUnixTimeSeconds();
                _local[entry.Key] = new HouseSnapshot
                {
                    Data = entry,
                    Source = HouseDataSource.Local,
                    FetchedAt = DateTimeOffset.Now
                };
            }
            LastLocalIngestAt = DateTimeOffset.Now;
        }
        DataUpdated?.Invoke();
    }

    /// <summary>获取某套房的合并视图（无数据返回 null）</summary>
    public HouseSnapshot? Get(HouseKey key)
    {
        lock (_lock)
        {
            var hasLocal = _local.TryGetValue(key, out var local);
            var hasRemote = _remote.TryGetValue(key, out var remote);

            if (hasLocal && hasRemote)
                return local!.Data.LastSeen >= remote!.Data.LastSeen ? local : remote;
            if (hasLocal) return local;
            if (hasRemote) return remote;
            return null;
        }
    }

    /// <summary>获取某服务器全部在售房屋（合并视图）</summary>
    public List<HouseSnapshot> GetServerSales(int serverId)
    {
        lock (_lock)
        {
            var keys = _remote.Keys.Where(k => k.Server == serverId)
                .Concat(_local.Keys.Where(k => k.Server == serverId))
                .ToHashSet();
            return keys.Select(Get).Where(s => s != null).Cast<HouseSnapshot>().ToList();
        }
    }

    public List<int> GetKnownServers()
    {
        lock (_lock)
        {
            return _remote.Keys.Select(k => k.Server)
                .Concat(_local.Keys.Select(k => k.Server))
                .Distinct().ToList();
        }
    }
}
