using Snet.Model.data;
using Snet.Utility;

namespace Snet.Iot.Daq.Core.handler;

/// <summary>
/// 每个采集实例独占一份解包模型缓存。仅由该实例的顺序消费者访问，退出消费后才允许清空。
/// 自动组包直接使用驱动给出的模型，手动配置按参数内容复用，避免每批重复解析相同 JSON。
/// </summary>
public sealed class BytesModelCache
{
    /// <summary>按地址保留最后一次成功解析的文本及其模型；不同设备的同名地址不会互相覆盖。</summary>
    private readonly Dictionary<string, (string Source, List<BytesModel> Models)> _models = new(StringComparer.Ordinal);

    /// <summary>解析一批数据携带的扩展参数。参数缺失时直接采集，参数存在但无有效模型时由调用方登记坏点。</summary>
    /// <param name="value">驱动上报的原始点位。手动指定的文件仍逐次读取，以感知原路径上的内容更新。</param>
    /// <returns>本批解包使用的映射，未配置或解析失败时为空。</returns>
    public List<BytesModel>? Resolve(AddressValue value)
    {
        if (value.AddressExtendParam is List<BytesModel> batch) return batch;
        if (value.AddressExtendParam is not string text || string.IsNullOrWhiteSpace(text)) return null;

        string key = value.AddressName;
        if (string.IsNullOrEmpty(key)) return null;
        if (_models.TryGetValue(key, out var cached) && cached.Source == text) return cached.Models;
        try
        {
            if (!text.IsJson())
                return File.Exists(text) ? FileHandler.FileToString(text).ToJsonEntity<List<BytesModel>>() : null;
            var models = text.ToJsonEntity<List<BytesModel>>();
            if (models is { Count: > 0 }) _models[key] = (text, models);
            return models;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or Newtonsoft.Json.JsonException or
            IOException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            // 禁止将旧配置解析出的正常结果回退给新参数。宿主按本次地址去重上报失败。
            return null;
        }
    }

    /// <summary>停止设备或替换配置后释放本轮使用的解析结果。</summary>
    public void Clear() => _models.Clear();
}
