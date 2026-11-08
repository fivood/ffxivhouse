using System.Net.Http;
using System.Net.Http.Json;
using FF14HouseReminder.Models;

namespace FF14HouseReminder.Services;

/// <summary>售楼中心 API 客户端（house.ffxiv.cyou）</summary>
public class HousingApiClient : IDisposable
{
    public const string BaseUrl = "https://house.ffxiv.cyou";
    public const string UserAgent = "FF14HouseReminder/0.1.0 (+https://github.com/fivood/ffxivhouse)";

    private readonly HttpClient _http;

    public HousingApiClient()
    {
        _http = new HttpClient
        {
            BaseAddress = new Uri(BaseUrl),
            Timeout = TimeSpan.FromSeconds(20)
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
    }

    /// <summary>直连超时/出错时的后备：自家 Worker 原样转发的同一份数据（它带 5 分钟缓存，连不上上游时还有旧缓存）</summary>
    private const string FallbackUrl = "https://ff14.70015.net/api/sales?raw=1&server=";

    /// <summary>
    /// 获取指定服务器当前在售房屋列表。直连售楼中心经常超时（曾连着两天拿不到），
    /// 拿不到就换自家 Worker 再试一次——不然插件扫描填的「首次出现时间」没人纠正，阶段全推错
    /// </summary>
    public async Task<List<HouseEntry>> GetSalesAsync(int serverId, CancellationToken ct = default)
    {
        try
        {
            return await _http.GetFromJsonAsync<List<HouseEntry>>($"/api/sales?server={serverId}", ct) ?? [];
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Logger.Warn($"直连售楼中心失败（{ex.GetType().Name}），改从云端取服务器 {serverId}");
            return await _http.GetFromJsonAsync<List<HouseEntry>>(FallbackUrl + serverId, ct) ?? [];
        }
    }

    /// <summary>获取指定服务器数据全量更新时间</summary>
    public async Task<long> GetUpdateTimeAsync(int serverId, CancellationToken ct = default)
    {
        return await _http.GetFromJsonAsync<long>($"/api/update_time?server={serverId}", ct);
    }

    public void Dispose() => _http.Dispose();
}
