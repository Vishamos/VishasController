using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VishasController.Mcp;

// MCP 도구가 받는 공간 프리셋 값(명세 15 §2.7, §2.8). 넣지 않은 값은 그대로다.
// image는 "생략"과 "null"을 구분해야 해서 setter가 불렸는지(ImageGiven)를 남긴다. JSON에 키가 있으면 null이어도 setter가 불린다.
// 모르는 이름은 Unknown에 담아 거부한다(조용히 버리면 AI가 저장된 줄 안다).

/// <summary>배경 면 하나(Vishamos 규약 §2.7)</summary>
public sealed class FaceInput
{
    [JsonPropertyName("on"), Description("면을 켤지. false면 그 자리는 투명")]
    public bool? On { get; set; }

    [JsonPropertyName("image"), Description("list_space_assets의 images에 있는 파일 이름. null은 공간의 원래 면(위치·크기·반복을 쓰지 않음). 생략하면 그대로")]
    public string? Image { get => _image; set { _image = value; ImageGiven = true; } }
    string? _image;

    /// <summary>image 키가 있었는지(null 포함)</summary>
    [JsonIgnore]
    public bool ImageGiven { get; private set; }

    [JsonPropertyName("x"), Description("원래 면 위치에서 옮긴 거리(미터), −100∼100")]
    public double? X { get; set; }

    [JsonPropertyName("y"), Description("−100∼100")]
    public double? Y { get; set; }

    [JsonPropertyName("z"), Description("−100∼100")]
    public double? Z { get; set; }

    [JsonPropertyName("size"), Description("그림 한 장의 가로(미터), 0.1∼200")]
    public double? Size { get; set; }

    [JsonPropertyName("repeat_x"), Description("가로 장수, 정수 1∼100")]
    public double? RepeatX { get; set; }

    [JsonPropertyName("repeat_y"), Description("세로 장수, 정수 1∼100")]
    public double? RepeatY { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>캐릭터 위치</summary>
public sealed class PoseInput
{
    [JsonPropertyName("x"), Description("미터, −10∼10(소수 둘째 자리로 반올림)")]
    public double? X { get; set; }

    [JsonPropertyName("y"), Description("미터, −10∼10")]
    public double? Y { get; set; }

    [JsonPropertyName("z"), Description("미터, −10∼10")]
    public double? Z { get; set; }

    [JsonPropertyName("yaw"), Description("Y축 회전(도), −180∼180(정수로 반올림)")]
    public double? Yaw { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>소품 하나(Vishamos 규약 §2.8)</summary>
public sealed class ObjectInput
{
    [JsonPropertyName("uid"), Description("있는 소품을 고칠 때 get_space_preset의 uid. 생략하면 새 소품을 추가한다(uid는 컨트롤러가 정함)")]
    public string? Uid { get; set; }

    [JsonPropertyName("preset"), Description("소품 종류 id(list_space_assets의 objects). 새로 추가할 때 필수. 있는 소품의 종류는 바꿀 수 없다(지우고 추가)")]
    public string? Preset { get; set; }

    [JsonPropertyName("on"), Description("보일지")]
    public bool? On { get; set; }

    [JsonPropertyName("image"), Description("list_space_assets의 images에 있는 파일 이름(그 종류의 image가 true일 때만). null은 그림 없음. 생략하면 그대로(새 소품은 그림 없음)")]
    public string? Image { get => _image; set { _image = value; ImageGiven = true; } }
    string? _image;

    /// <summary>image 키가 있었는지(null 포함)</summary>
    [JsonIgnore]
    public bool ImageGiven { get; private set; }

    [JsonPropertyName("x"), Description("공간 기준 위치(미터), −100∼100. 새 소품의 기본은 0")]
    public double? X { get; set; }

    [JsonPropertyName("y"), Description("−100∼100")]
    public double? Y { get; set; }

    [JsonPropertyName("z"), Description("−100∼100")]
    public double? Z { get; set; }

    [JsonPropertyName("rx"), Description("회전(도), −180∼180(정수로 반올림)")]
    public double? Rx { get; set; }

    [JsonPropertyName("ry"), Description("−180∼180")]
    public double? Ry { get; set; }

    [JsonPropertyName("rz"), Description("−180∼180")]
    public double? Rz { get; set; }

    [JsonPropertyName("size"), Description("배율(그림 소품은 그림 가로 미터), 0.1∼200. 새 소품의 기본은 1")]
    public double? Size { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; set; }
}
