using System.Text.Json;
using System.Text.Json.Serialization;

namespace VishasController;

/// <summary>
/// 덱에 보일 Vishamos 목록의 즐겨찾기(명세 16 §3.5). 프리셋·색 프리셋·공간 프리셋·OBS 장면은 각 항목의 Favorite에 둔다.
/// 지금 목록에 없는 id는 지우지 않는다(덱이 숨긴다).
/// </summary>
[JsonConverter(typeof(Converter))]
public sealed class DeckSettings
{
    public List<string> Spaces { get; set; } = new();         // 공간 줄 id
    public List<string> SpaceOrigins { get; set; } = new();   // 원본을 켠 공간 id
    public Dictionary<string, List<string>> Outfits { get; set; } = new();      // 캐릭터 id → 의상 id
    public Dictionary<string, List<string>> Weapons { get; set; } = new();      // 캐릭터 id → 주무기 id(맨손은 "")
    public Dictionary<string, List<string>> SubWeapons { get; set; } = new();   // 캐릭터 id → 보조무기 id(없음은 "")

    public static bool Has(Dictionary<string, List<string>> map, string key, string id) => map.TryGetValue(key, out var list) && list.Contains(id);

    /// <summary>켜져 있으면 끄고 아니면 켠다. 돌려주는 값은 바뀐 뒤의 상태</summary>
    public static bool Toggle(List<string> list, string id)
    {
        if (list.Remove(id)) return false;
        list.Add(id);
        return true;
    }

    /// <summary>캐릭터별 목록에서 켜고 끈다</summary>
    public static bool Toggle(Dictionary<string, List<string>> map, string key, string id)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new();
        return Toggle(list, id);
    }

    /// <summary>형식이 틀린 값 때문에 설정 전체를 못 읽지 않도록, 틀린 값은 빈 목록으로 읽는다</summary>
    sealed class Converter : JsonConverter<DeckSettings>
    {
        public override DeckSettings Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            var deck = new DeckSettings();
            if (root.ValueKind != JsonValueKind.Object) return deck;
            foreach (var p in root.EnumerateObject())
            {
                if (p.NameEquals(nameof(Spaces))) deck.Spaces = ReadList(p.Value);
                else if (p.NameEquals(nameof(SpaceOrigins))) deck.SpaceOrigins = ReadList(p.Value);
                else if (p.NameEquals(nameof(Outfits))) deck.Outfits = ReadMap(p.Value);
                else if (p.NameEquals(nameof(Weapons))) deck.Weapons = ReadMap(p.Value);
                else if (p.NameEquals(nameof(SubWeapons))) deck.SubWeapons = ReadMap(p.Value);
            }
            return deck;
        }

        public override void Write(Utf8JsonWriter writer, DeckSettings value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WritePropertyName(nameof(Spaces));
            JsonSerializer.Serialize(writer, value.Spaces, options);
            writer.WritePropertyName(nameof(SpaceOrigins));
            JsonSerializer.Serialize(writer, value.SpaceOrigins, options);
            writer.WritePropertyName(nameof(Outfits));
            JsonSerializer.Serialize(writer, value.Outfits, options);
            writer.WritePropertyName(nameof(Weapons));
            JsonSerializer.Serialize(writer, value.Weapons, options);
            writer.WritePropertyName(nameof(SubWeapons));
            JsonSerializer.Serialize(writer, value.SubWeapons, options);
            writer.WriteEndObject();
        }

        static List<string> ReadList(JsonElement e) => e.ValueKind == JsonValueKind.Array
            ? e.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).Distinct().ToList()
            : new();

        static Dictionary<string, List<string>> ReadMap(JsonElement e)
        {
            var map = new Dictionary<string, List<string>>();
            if (e.ValueKind != JsonValueKind.Object) return map;
            foreach (var p in e.EnumerateObject()) map[p.Name] = ReadList(p.Value);
            return map;
        }
    }
}
