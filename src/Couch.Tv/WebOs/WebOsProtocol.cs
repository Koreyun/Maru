using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Couch.Tv.WebOs;

/// <summary>
/// LG webOS's remote-control protocol (SSAP): JSON messages over a WebSocket on the TV,
/// wss://&lt;tv&gt;:3001. A client registers with a client key the TV handed out at pairing, then
/// sends requests with ssap:// URIs and reads responses with the same id.
/// </summary>
public static class WebOsProtocol
{
    public const string SwitchInput = "ssap://tv/switchInput";
    public const string ForegroundApp = "ssap://com.webos.applicationManager/getForegroundAppInfo";
    public const string PowerState = "ssap://com.webos.service.tvpower/power/getPowerState";
    public const string TurnOnScreen = "ssap://com.webos.service.tvpower/power/turnOnScreen";
    public const string Launch = "ssap://system.launcher/launch";
    public const string TurnOff = "ssap://system/turnOff";
    /// <summary>Subscribed: answers at once, then again on every change (with a soundbar on ARC, its volume).</summary>
    public const string GetVolume = "ssap://audio/getVolume";

    /// <summary>
    /// The identity Maru pairs as: its own unsigned manifest, so the TV shows "Maru" in its Accept
    /// prompt. A client key is honoured only with the manifest it was issued for, so changing this
    /// means pairing again. Not LG's public
    /// test-signed "LG Remote App" manifest: on 2026-11-29 the TV refused that one ("403 Pairing
    /// rejected: blacklisted certificate detected") and revoked the keys paired with it.
    /// </summary>
    public const string Manifest = """
        {
          "manifestVersion": 1,
          "appVersion": "1.0",
          "appId": "com.maru.couch",
          "vendorId": "com.maru",
          "localizedAppNames": { "": "Maru" },
          "localizedVendorNames": { "": "Maru" },
          "permissions": ["LAUNCH", "CONTROL_INPUT_TV", "CONTROL_POWER", "READ_RUNNING_APPS", "READ_INPUT_DEVICE_LIST",
            "READ_POWER_STATE", "READ_CURRENT_CHANNEL", "READ_INSTALLED_APPS", "CONTROL_AUDIO",
            "CONTROL_DISPLAY", "CONTROL_TV_SCREEN", "READ_APP_STATUS"]
        }
        """;

    /// <summary>
    /// The register message. With the saved client key it never prompts when the key is good;
    /// without one (pairing) the TV shows its Accept prompt and answers with a new key.
    /// </summary>
    public static string Register(string? clientKey)
    {
        var payload = new JsonObject();
        if (!string.IsNullOrEmpty(clientKey)) payload["client-key"] = clientKey;
        payload["forcePairing"] = false;
        payload["manifest"] = JsonNode.Parse(Manifest);
        payload["pairingType"] = "PROMPT";
        return new JsonObject
        {
            ["type"] = "register",
            ["id"] = "register_0",
            ["payload"] = payload,
        }.ToJsonString();
    }

    /// <summary>The TV's network facts: {"wiredInfo": {...}, "wifiInfo": {...}}, each with ipAddress and macAddress.</summary>
    public const string ConnectionInfo = "ssap://com.webos.service.connectionmanager/getinfo";

    /// <summary>
    /// The MAC of the connection the TV is using, from a getinfo answer: the one whose address
    /// is <paramref name="address"/>, else the connected one (wired first). Null if none is given.
    /// </summary>
    public static string? MacFrom(JsonElement payload, string address)
    {
        if (payload.ValueKind != JsonValueKind.Object) return null;
        var links = new[] { "wiredInfo", "wifiInfo" }
            .Select(name => payload.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : (JsonElement?)null)
            .Where(v => v is not null).Select(v => v!.Value).ToList();
        string host = address.Split(':')[0].Trim();
        var pick = links.FirstOrDefault(l => Text(l, "ipAddress") == host && Text(l, "macAddress") is { Length: > 0 });
        if (pick.ValueKind == JsonValueKind.Undefined)
            pick = links.FirstOrDefault(l => Text(l, "status") == "connected" && Text(l, "macAddress") is { Length: > 0 });
        return pick.ValueKind == JsonValueKind.Undefined ? null : Text(pick, "macAddress");
    }

    /// <summary>A subscription: the TV answers with this id on every change until the connection closes.</summary>
    public static string Subscribe(string id, string uri) => new JsonObject
    {
        ["type"] = "subscribe",
        ["id"] = id,
        ["uri"] = uri,
    }.ToJsonString();

    /// <summary>
    /// The volume in a getVolume answer. Newer TVs nest it in volumeStatus (for
    /// example {"volumeStatus":{"volume":8,"muteStatus":false,"soundOutput":"external_arc",...}});
    /// older ones put volume and muted at the top.
    /// </summary>
    public static Couch.Core.Audio.Surround.TvVolume? Volume(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) return null;
        var s = payload.TryGetProperty("volumeStatus", out var vs) && vs.ValueKind == JsonValueKind.Object ? vs : payload;
        if (!s.TryGetProperty("volume", out var v) || !v.TryGetInt32(out int level)) return null;
        bool muted = (s.TryGetProperty("muteStatus", out var m) || s.TryGetProperty("muted", out m)) && m.ValueKind == JsonValueKind.True;
        string output = Text(s, "soundOutput") ?? Text(payload, "scenario") ?? "";
        return new(level, muted, output);
    }

    public static string Request(string id, string uri, JsonObject? payload = null) => new JsonObject
    {
        ["id"] = id,
        ["type"] = "request",
        ["uri"] = uri,
        ["payload"] = payload ?? new JsonObject(),
    }.ToJsonString();

    /// <summary>switchInput's payload: {"inputId": "HDMI_1"}.</summary>
    public static JsonObject InputPayload(string inputId) => new() { ["inputId"] = inputId };

    /// <summary>The app webOS shows for an input: HDMI_1 is com.webos.app.hdmi1.</summary>
    public static string InputApp(string inputId) =>
        "com.webos.app." + inputId.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();

    /// <summary>A Wake-on-LAN magic packet: six 0xFF bytes, then the MAC sixteen times. Null if the MAC does not parse.</summary>
    public static byte[]? MagicPacket(string mac)
    {
        string hex = new string(mac.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12 || mac.Count(char.IsLetterOrDigit) != 12) return null;
        var bytes = new byte[6];
        for (int i = 0; i < 6; i++) bytes[i] = byte.Parse(hex.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var packet = new byte[6 + 16 * 6];
        for (int i = 0; i < 6; i++) packet[i] = 0xFF;
        for (int r = 0; r < 16; r++) bytes.CopyTo(packet, 6 + r * 6);
        return packet;
    }

    /// <summary>One message from the TV: its type, id and payload (a copy, safe to keep).</summary>
    public sealed record Message(string Type, string? Id, JsonElement Payload, string? Error);

    public static Message? Parse(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string type = root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "";
            string? id = root.TryGetProperty("id", out var i) ? i.ValueKind == JsonValueKind.String ? i.GetString() : i.GetRawText() : null;
            JsonElement payload = root.TryGetProperty("payload", out var p) ? p.Clone() : default;
            string? error = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            return new Message(type, id, payload, error);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>A string property of a payload, or null.</summary>
    public static string? Text(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>returnValue of a payload: true, false, or null when it is not there.</summary>
    public static bool? ReturnValue(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("returnValue", out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean() : null;
}
