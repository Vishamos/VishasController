using System.Text.Json;
using System.Text.Json.Nodes;

namespace VishasController.Net;

/// <summary>동작 키·구성 키 항목 하나(Vishamos 규약 §2). 쓰지 않는 칸은 무시한다.</summary>
public sealed class KeyEntry
{
    public const string InputKey = "key";
    public const string InputMouse = "mouse";
    public const string InputDetect = "detect";

    public string Input { get; set; } = InputKey;
    /// <summary>키(0∼255) 또는 마우스(1∼5) 번호</summary>
    public int Code { get; set; }
    public string Group { get; set; } = "";
    /// <summary>감지: 보낼 값. null이면 "감지 없음"</summary>
    public string? Value { get; set; }
    /// <summary>감지: from 키를 넣을지(false면 "(안 씀)")</summary>
    public bool HasFrom { get; set; }
    public string? From { get; set; }
    public string Layer { get; set; } = "";
    public string State { get; set; } = "";
    public string Type { get; set; } = "once";
    public int Set { get; set; }
}

/// <summary>
/// Vishamos의 action_keys·set_keys·move_keys 세 목록(명세 11 §2). 받을 때는 규약 형식을 엄격히 검사하고,
/// 하나라도 맞지 않으면 null이다(그대로 저장하면 그 항목이 사라지므로).
/// </summary>
public sealed class KeyLists
{
    public static readonly string[] Directions = ["forward", "back", "left", "right"];

    public List<KeyEntry> Action { get; } = new();
    public List<KeyEntry> Set { get; } = new();
    public Dictionary<string, List<int>> Move { get; } = Directions.ToDictionary(d => d, _ => new List<int>());

    public int MoveDirectionCount => Move.Values.Count(v => v.Count > 0);

    public static KeyLists? Parse(JsonElement action, JsonElement set, JsonElement move)
    {
        var lists = new KeyLists();
        if (action.ValueKind != JsonValueKind.Array || set.ValueKind != JsonValueKind.Array || move.ValueKind != JsonValueKind.Object) return null;
        foreach (var item in action.EnumerateArray())
            if (ParseEntry(item, isAction: true) is { } e) lists.Action.Add(e); else return null;
        foreach (var item in set.EnumerateArray())
            if (ParseEntry(item, isAction: false) is { } e) lists.Set.Add(e); else return null;
        foreach (var dir in Directions)
        {
            if (!move.TryGetProperty(dir, out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
            foreach (var v in arr.EnumerateArray())
            {
                if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var code) || code is < 0 or > 255) return null;
                lists.Move[dir].Add(code);
            }
        }
        return lists;
    }

    static KeyEntry? ParseEntry(JsonElement item, bool isAction)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        var e = new KeyEntry { Input = MessageParser.GetString(item, "input") };
        switch (e.Input)
        {
            case KeyEntry.InputKey or KeyEntry.InputMouse:
                if (!item.TryGetProperty("code", out var c) || c.ValueKind != JsonValueKind.Number || !c.TryGetInt32(out var code)) return null;
                if (e.Input == KeyEntry.InputKey ? code is < 0 or > 255 : code is < 1 or > 5) return null;
                e.Code = code;
                break;
            case KeyEntry.InputDetect:
                if (!item.TryGetProperty("group", out var g) || g.ValueKind != JsonValueKind.String || g.GetString() is not { Length: > 0 } group) return null;
                e.Group = group;
                if (!TryNullableString(item, "value", required: true, out var value, out _)) return null;
                e.Value = value;
                if (!TryNullableString(item, "from", required: false, out var from, out var hasFrom)) return null;
                e.From = from;
                e.HasFrom = hasFrom;
                break;
            default:
                return null;
        }
        if (isAction)
        {
            if (item.TryGetProperty("layer", out var l) && l.ValueKind == JsonValueKind.String && l.GetString() is { Length: > 0 } layer) e.Layer = layer; else return null;
            if (item.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.String && s.GetString() is { Length: > 0 } state) e.State = state; else return null;
            var type = MessageParser.GetString(item, "type");
            if (type is not ("once" or "hold")) return null;
            e.Type = type;
        }
        else
        {
            if (!item.TryGetProperty("set", out var st) || st.ValueKind != JsonValueKind.Number || !st.TryGetInt32(out var setNo) || setNo < 0) return null;
            e.Set = setNo;
        }
        return e;
    }

    /// <summary>문자열 또는 null인 키. 키가 없으면 required일 때 실패, 아니면 present=false로 성공</summary>
    static bool TryNullableString(JsonElement obj, string key, bool required, out string? value, out bool present)
    {
        value = null;
        present = obj.TryGetProperty(key, out var v);
        if (!present) return !required;
        if (v.ValueKind == JsonValueKind.Null) return true;
        if (v.ValueKind != JsonValueKind.String) return false;
        value = v.GetString();
        return true;
    }

    /// <summary>config.set으로 보낼 data(명세 11 §2.14)</summary>
    public string ToJson()
    {
        var data = new JsonObject
        {
            ["action_keys"] = new JsonArray(Action.Select(e => ToNode(e, isAction: true)).ToArray()),
            ["set_keys"] = new JsonArray(Set.Select(e => ToNode(e, isAction: false)).ToArray()),
        };
        var move = new JsonObject();
        foreach (var dir in Directions) move[dir] = new JsonArray(Move[dir].Select(c => (JsonNode)JsonValue.Create(c)).ToArray());
        data["move_keys"] = move;
        return data.ToJsonString();
    }

    static JsonNode ToNode(KeyEntry e, bool isAction)
    {
        var o = new JsonObject { ["input"] = e.Input };
        if (e.Input == KeyEntry.InputDetect)
        {
            o["group"] = e.Group;
            o["value"] = e.Value;
            if (e.HasFrom) o["from"] = e.From;
        }
        else o["code"] = e.Code;
        if (isAction)
        {
            o["layer"] = e.Layer;
            o["state"] = e.State;
            o["type"] = e.Type;
        }
        else o["set"] = e.Set;
        return o;
    }
}
