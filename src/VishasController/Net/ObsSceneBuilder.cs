using System.Text.Json;
using System.Text.Json.Nodes;

namespace VishasController.Net;

/// <summary>게임 장면 안의 소스 하나(감시 장면에 넣을 후보)</summary>
public sealed record ObsSourceItem(int ItemId, string SourceUuid, string Name);

/// <summary>
/// 감시 장면 자동 생성(명세 08 §3.5a). OBS에 쓰는 것은 새 장면과 그 안의 항목뿐이고,
/// 게임 장면(방송 장면)은 GetSceneItemList·GetSceneItemTransform으로 읽기만 한다.
/// 보내는 요청: GetSceneItemList, GetSceneList, CreateScene, GetSceneItemTransform, CreateSceneItem,
/// SetSceneItemTransform, RemoveScene(실패 때 만들다 만 새 장면만).
/// </summary>
public static class ObsSceneBuilder
{
    // 위치·크기만 복사한다. 자르기(crop*)는 복사하지 않는다(명세 08 §3.5a).
    static readonly string[] TransformKeys =
    [
        "positionX", "positionY", "rotation", "scaleX", "scaleY", "alignment",
        "boundsType", "boundsAlignment", "boundsWidth", "boundsHeight",
    ];

    // 새 장면 이름에 쓰는 게임 장면 이름의 최대 글자 수(명세 08 §3.5a)
    const int MaxGameNameLength = 64;

    /// <summary>OBS에서 받은 장면 이름에서 제어 문자를 빼고 앞뒤 공백을 떼고 길이를 자른다.</summary>
    internal static string CleanSceneName(string name)
    {
        var s = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (s.Length > MaxGameNameLength)
        {
            var cut = MaxGameNameLength;
            if (char.IsHighSurrogate(s[cut - 1])) cut--;   // 이모지 등 두 칸 글자를 반으로 자르지 않는다
            s = s[..cut].TrimEnd();
        }
        return s.Length > 0 ? s : "장면";
    }

    /// <summary>게임 장면의 소스 목록(읽기만)</summary>
    public static async Task<IReadOnlyList<ObsSourceItem>> GetSourcesAsync(ObsConnection obs, string sceneUuid, CancellationToken ct)
    {
        var d = await obs.RequestAsync("GetSceneItemList", new JsonObject { ["sceneUuid"] = sceneUuid }, ct);
        var list = new List<ObsSourceItem>();
        if (d.ValueKind == JsonValueKind.Object && d.TryGetProperty("sceneItems", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in arr.EnumerateArray())
            {
                if (!s.TryGetProperty("sceneItemId", out var id) || !id.TryGetInt32(out var itemId)) continue;
                var uuid = s.TryGetProperty("sourceUuid", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
                var name = s.TryGetProperty("sourceName", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                if (string.IsNullOrEmpty(uuid)) continue;
                list.Add(new ObsSourceItem(itemId, uuid, name ?? ""));
            }
        }
        return list;
    }

    /// <summary>
    /// `감시_&lt;게임 장면 이름&gt;` 장면을 만들고 고른 소스를 같은 위치·크기로 넣는다. 실패하면 새 장면을 지우고 예외를 다시 던진다.
    /// </summary>
    public static async Task<ObsSceneInfo> CreateWatchSceneAsync(
        ObsConnection obs, string gameSceneUuid, string gameSceneName, IReadOnlyList<ObsSourceItem> chosen, CancellationToken ct)
    {
        var (scenes, _) = await obs.GetSceneListAsync(ct);
        var taken = scenes.Select(s => s.Name).ToHashSet();
        var baseName = $"감시_{CleanSceneName(gameSceneName)}";
        var name = baseName;
        for (var i = 1; taken.Contains(name); i++) name = $"{baseName}_{i}";

        var created = await obs.RequestAsync("CreateScene", new JsonObject { ["sceneName"] = name }, ct);
        var newUuid = created.ValueKind == JsonValueKind.Object && created.TryGetProperty("sceneUuid", out var u)
            && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
        if (string.IsNullOrEmpty(newUuid)) throw new InvalidDataException("CreateScene 응답에 sceneUuid 없음");

        try
        {
            foreach (var item in chosen)
            {
                var t = await obs.RequestAsync("GetSceneItemTransform",
                    new JsonObject { ["sceneUuid"] = gameSceneUuid, ["sceneItemId"] = item.ItemId }, ct);
                var added = await obs.RequestAsync("CreateSceneItem",
                    new JsonObject { ["sceneUuid"] = newUuid, ["sourceUuid"] = item.SourceUuid, ["sceneItemEnabled"] = true }, ct);
                if (added.ValueKind != JsonValueKind.Object || !added.TryGetProperty("sceneItemId", out var idEl) || !idEl.TryGetInt32(out var newId))
                    throw new InvalidDataException("CreateSceneItem 응답에 sceneItemId 없음");

                var transform = new JsonObject();
                if (t.ValueKind == JsonValueKind.Object && t.TryGetProperty("sceneItemTransform", out var src) && src.ValueKind == JsonValueKind.Object)
                    foreach (var key in TransformKeys)
                        if (src.TryGetProperty(key, out var v) && !SkipBounds(src, key, v)) transform[key] = JsonNode.Parse(v.GetRawText());
                await obs.RequestAsync("SetSceneItemTransform",
                    new JsonObject { ["sceneUuid"] = newUuid, ["sceneItemId"] = newId, ["sceneItemTransform"] = transform }, ct);
            }
        }
        catch
        {
            // 만들다 만 새 장면만 지운다. 정리 자체가 실패해도 원래 예외를 돌려준다.
            try { await obs.RequestAsync("RemoveScene", new JsonObject { ["sceneUuid"] = newUuid }, CancellationToken.None); }
            catch { /* 연결이 끊긴 경우 등 */ }
            throw;
        }
        return new ObsSceneInfo(newUuid, name);
    }

    /// <summary>
    /// 경계 상자 크기는 보내지 않을 때가 있다. 경계 상자가 없는 소스는 OBS가 크기를 0으로 알려 주는데,
    /// SetSceneItemTransform은 1 미만을 거절한다(코드 402). 경계 상자 종류가 없음이거나 값이 1 미만이면 뺀다.
    /// </summary>
    static bool SkipBounds(JsonElement src, string key, JsonElement value)
    {
        if (key is not ("boundsWidth" or "boundsHeight")) return false;
        var noBounds = src.TryGetProperty("boundsType", out var bt) && bt.ValueKind == JsonValueKind.String
            && bt.GetString() == "OBS_BOUNDS_NONE";
        return noBounds || !value.TryGetDouble(out var d) || d < 1.0;
    }
}
