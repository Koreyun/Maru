using System.Globalization;
using System.Text;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Core.Remote;

/// <summary>
/// The phone remote's two pages, as one self-contained HTML document each (no files, fonts or
/// scripts from anywhere else; the Content-Security-Policy in RemoteApi forbids them anyway).
/// Calm and dark like the TV: the design system's colours, radii and spacing (DesignTokens and
/// DesignTokens.PhoneRemote, turned into CSS variables here), Inter when the phone has it.
/// </summary>
public static class RemotePage
{
    public const string PairTitle = "Pair with " + Brand.AppName;
    public static readonly string PairHelp = "Enter the six-digit code on the TV. In " + Brand.AppName + ": Settings, "
        + Couch.Core.Settings.SettingsCatalog.GroupLabel(Couch.Core.Settings.SettingGroup.ControllersAndRemote) + ", Phone remote, Pair a phone.";
    public const string RemoteTitle = Brand.AppName + " remote";
    public const string NotOnTv = Brand.AppName + " isn't open on the TV.";

    /// <summary>The buttons the remote page offers, in page order (a test holds this to RemoteButton).</summary>
    public static IReadOnlyList<RemoteButton> Offered { get; } =
    [
        RemoteButton.Up, RemoteButton.Left, RemoteButton.A, RemoteButton.Right, RemoteButton.Down,
        RemoteButton.B, RemoteButton.X, RemoteButton.Y, RemoteButton.View, RemoteButton.Menu,
        RemoteButton.Back10, RemoteButton.PlayPause, RemoteButton.Forward10,
        RemoteButton.VolumeDown, RemoteButton.Mute, RemoteButton.VolumeUp,
        RemoteButton.Erase, RemoteButton.Desk,
    ];

    /// <summary>The design system as CSS variables (colours from the default theme with the chosen accent).</summary>
    public static string Css(string accentHex)
    {
        var c = T.Colors.All.ToDictionary(x => x.Name, x => x.Value);
        string Rgba(Couch.Core.Design.DesignColor d) => d.A == 255 ? d.Hex
            : $"rgba({d.R},{d.G},{d.B},{(d.A / 255.0).ToString("0.###", CultureInfo.InvariantCulture)})";
        string Px(double v) => v.ToString("0.##", CultureInfo.InvariantCulture) + "px";
        var r = T.PhoneRemote.RoundButton;
        return $$"""
:root{--bg:{{Rgba(T.Colors.BgBase)}};--raised:{{Rgba(T.Colors.BgRaised)}};--control:{{Rgba(T.Colors.BgControl)}};--edge:{{Rgba(T.Colors.GlassEdge)}};
--text:{{Rgba(T.Colors.TextPrimary)}};--text2:{{Rgba(T.Colors.TextSecondary)}};--text3:{{Rgba(T.Colors.TextTertiary)}};
--focus:{{Rgba(T.Colors.FocusFill)}};--onfocus:{{Rgba(T.Colors.TextOnFocus)}};--accent:{{accentHex}};--error:{{Rgba(T.Colors.Error)}};--success:{{Rgba(T.Colors.Success)}};
--ga:{{Rgba(T.Colors.GlyphA)}};--gb:{{Rgba(T.Colors.GlyphB)}};--gx:{{Rgba(T.Colors.GlyphX)}};--gy:{{Rgba(T.Colors.GlyphY)}};
--s:{{Px(T.Space.S)}};--m:{{Px(T.Space.M)}};--l:{{Px(T.Space.L)}};--xl:{{Px(T.Space.Xl)}};--xs:{{Px(T.Space.Xs)}};
--rs:{{Px(T.Radius.Cover)}};--rm:{{Px(T.Radius.Card)}};--rl:{{Px(T.Radius.Card)}};
--round:{{Px(r)}};--field:{{Px(T.PhoneRemote.FieldHeight)}};--dpad:{{Px(T.PhoneRemote.DpadSide)}};--centre:{{Px(T.PhoneRemote.CentreSide)}};
--body:{{Px(T.PhoneRemote.BodySize)}};--small:{{Px(T.PhoneRemote.SmallSize)}};--title:{{Px(T.PhoneRemote.TitleSize)}};--code:{{Px(T.PhoneRemote.CodeSize)}};--max:{{Px(T.PhoneRemote.PageMaxWidth)}}}
*{box-sizing:border-box;-webkit-tap-highlight-color:transparent}
html,body{margin:0;background:var(--bg);color:var(--text);font-family:{{T.Type.FontFamily}},system-ui,-apple-system,"Segoe UI",Roboto,sans-serif;font-size:var(--body);line-height:1.35}
body{min-height:100vh;display:flex;justify-content:center;-webkit-user-select:none;user-select:none;touch-action:manipulation}
main{width:100%;max-width:var(--max);padding:var(--l) var(--l) var(--xl);display:flex;flex-direction:column;gap:var(--l)}
header{display:flex;align-items:baseline;justify-content:space-between;gap:var(--m)}
h1{font-size:var(--title);font-weight:700;letter-spacing:-0.015em;margin:0}
p{margin:0;color:var(--text2)}
.status{font-size:var(--small);color:var(--text3);font-weight:500}
.status.off{color:var(--error)}
button{font:inherit;color:var(--text);background:var(--control);border:1px solid var(--edge);border-radius:var(--rm);cursor:pointer;transition:transform .15s,background-color .15s,color .15s}
button:active,button.held{background:var(--focus);color:var(--onfocus);transform:scale(.96)}
button:disabled{opacity:.3}
.dpad{position:relative;width:var(--dpad);height:var(--dpad);margin:0 auto;border-radius:50%;background:var(--raised);border:1px solid var(--edge)}
.dpad button{position:absolute;border:none;background:transparent;width:calc(var(--dpad)/3);height:calc(var(--dpad)/3);border-radius:50%;display:flex;align-items:center;justify-content:center}
.dpad .up{top:0;left:calc(var(--dpad)/3)}.dpad .down{bottom:0;left:calc(var(--dpad)/3)}
.dpad .left{left:0;top:calc(var(--dpad)/3)}.dpad .right{right:0;top:calc(var(--dpad)/3)}
.dpad .ok{width:var(--centre);height:var(--centre);left:calc((var(--dpad) - var(--centre))/2);top:calc((var(--dpad) - var(--centre))/2);background:var(--control);border:1px solid var(--edge);font-weight:600}
.dpad button:active,.dpad button.held{background:var(--focus);color:var(--onfocus)}
svg{width:28px;height:28px;fill:none;stroke:currentColor;stroke-width:2.5;stroke-linecap:round;stroke-linejoin:round}
.row{display:flex;justify-content:space-between;gap:var(--xs)}
.cell{min-width:0;flex:1}
.round{width:var(--round);height:var(--round);border-radius:50%;display:flex;align-items:center;justify-content:center;font-weight:600;flex:none}
.glyph{width:28px;height:28px;border-radius:50%;display:inline-flex;align-items:center;justify-content:center;font-size:var(--small);font-weight:700;color:var(--bg)}
.ga{background:var(--ga)}.gb{background:var(--gb)}.gx{background:var(--gx)}.gy{background:var(--gy)}
button:active .glyph,button.held .glyph{outline:2px solid var(--onfocus)}
.label{display:block;font-size:var(--small);color:var(--text3);text-align:center;margin-top:var(--xs);font-weight:500}
.cell{display:flex;flex-direction:column;align-items:center}
.type{display:flex;gap:var(--s)}
input{font:inherit;flex:1;min-width:0;height:var(--field);border-radius:var(--rm);border:1px solid var(--edge);background:var(--raised);color:var(--text);padding:0 var(--m);-webkit-user-select:text;user-select:text}
input:focus{outline:2px solid var(--accent);outline-offset:0}
.wide{height:var(--field);padding:0 var(--l);font-weight:600}
.primary{background:var(--focus);color:var(--onfocus)}
.code{font-size:var(--code);letter-spacing:.3em;text-align:center;font-variant-numeric:tabular-nums}
.message{min-height:1.4em;font-size:var(--small);color:var(--text3)}
.message.bad{color:var(--error)}.message.good{color:var(--success)}
.desk{margin-top:var(--s);background:transparent}
.hidden{display:none}
""";
    }

    /// <summary>The page a phone without a token sees: one field for the code on the TV.</summary>
    public static string Pairing(string accentHex) => Document(PairTitle, accentHex, $$$"""
<main>
<header><h1>{{{Html(PairTitle)}}}</h1></header>
<p>{{{Html(PairHelp)}}}</p>
<form id="pair" autocomplete="off">
<div class="type"><input id="code" class="code" inputmode="numeric" pattern="[0-9]*" maxlength="{{{RemotePairing.CodeDigits}}}" autocomplete="one-time-code" aria-label="Code" autofocus>
</div>
<p style="margin-top:var(--m)"><button class="wide primary" style="width:100%" type="submit">Pair</button></p>
</form>
<p id="msg" class="message" role="status"></p>
</main>
<script>
const f=document.getElementById('pair'),c=document.getElementById('code'),m=document.getElementById('msg');
f.addEventListener('submit',async e=>{e.preventDefault();m.className='message';m.textContent='Pairing…';
try{const r=await fetch('/api/pair',{method:'POST',headers:{'Content-Type':'application/json','X-Maru-Remote':'1'},body:JSON.stringify({code:c.value})});
const j=await r.json();if(j.ok){m.className='message good';m.textContent=j.message;setTimeout(()=>location.replace('/'),600);}else{m.className='message bad';m.textContent=j.message;c.select();}}
catch(_){m.className='message bad';m.textContent='The PC did not answer. Is it on the same Wi-Fi?';}});
</script>
""");

    /// <summary>The remote itself, for a phone with a valid token.</summary>
    public static string Remote(string accentHex)
    {
        static string Svg(string path) => $"<svg viewBox=\"0 0 24 24\" aria-hidden=\"true\"><path d=\"{path}\"/></svg>";
        string B(RemoteButton b, string css, string inner, string label, bool repeat = false) =>
            $"<button type=\"button\" class=\"{css}\" data-b=\"{RemoteButtons.Name(b)}\"{(repeat ? " data-repeat" : "")} aria-label=\"{Html(label)}\">{inner}</button>";
        string Cell(RemoteButton b, string inner, string label, bool repeat = false) =>
            $"<div class=\"cell\">{B(b, "round", inner, label, repeat)}<span class=\"label\">{Html(label)}</span></div>";
        var delay = (int)T.PhoneRemote.RepeatDelay.TotalMilliseconds;
        var every = (int)T.PhoneRemote.RepeatInterval.TotalMilliseconds;
        return Document(RemoteTitle, accentHex, $$$"""
<main>
<header><h1>{{{Html(Brand.AppName)}}}</h1><span id="status" class="status" role="status">Connected</span></header>
<div class="dpad">
{{{B(RemoteButton.Up, "up", Svg("M6 15l6-6 6 6"), "Up", repeat: true)}}}
{{{B(RemoteButton.Left, "left", Svg("M15 6l-6 6 6 6"), "Left", repeat: true)}}}
{{{B(RemoteButton.A, "ok", "<span class=\"glyph ga\">A</span>", "Select")}}}
{{{B(RemoteButton.Right, "right", Svg("M9 6l6 6-6 6"), "Right", repeat: true)}}}
{{{B(RemoteButton.Down, "down", Svg("M6 9l6 6 6-6"), "Down", repeat: true)}}}
</div>
<div class="row">
{{{Cell(RemoteButton.B, "<span class=\"glyph gb\">B</span>", "Back")}}}
{{{Cell(RemoteButton.X, "<span class=\"glyph gx\">X</span>", "Options")}}}
{{{Cell(RemoteButton.Y, "<span class=\"glyph gy\">Y</span>", "Search")}}}
{{{Cell(RemoteButton.View, Svg("M4 5h10v10H4zM10 9h10v10H10"), "Quick menu")}}}
{{{Cell(RemoteButton.Menu, Svg("M5 7h14M5 12h14M5 17h14"), "Menu")}}}
</div>
<div class="row" style="justify-content:center;gap:var(--xl)">
{{{Cell(RemoteButton.Back10, Svg("M11 7l-5 5 5 5M18 7l-5 5 5 5"), "Back 10 s", repeat: true)}}}
{{{Cell(RemoteButton.PlayPause, Svg("M8 6v12M16 6v12"), "Play or pause")}}}
{{{Cell(RemoteButton.Forward10, Svg("M13 7l5 5-5 5M6 7l5 5-5 5"), "Ahead 10 s", repeat: true)}}}
</div>
<div id="volume" class="row hidden" style="justify-content:center;gap:var(--xl)">
{{{Cell(RemoteButton.VolumeDown, Svg("M4 9h4l5-4v14l-5-4H4zM17 12h4"), "TV volume down", repeat: true)}}}
{{{Cell(RemoteButton.Mute, Svg("M4 9h4l5-4v14l-5-4H4zM17 9l4 6M21 9l-4 6"), "Mute")}}}
{{{Cell(RemoteButton.VolumeUp, Svg("M4 9h4l5-4v14l-5-4H4zM17 12h4M19 10v4"), "TV volume up", repeat: true)}}}
</div>
<form id="type" class="type" autocomplete="off">
<input id="text" maxlength="{{{RemoteButtons.MaxText}}}" placeholder="Type into search" enterkeyhint="send" aria-label="Text to type">
{{{B(RemoteButton.Erase, "wide", Svg("M20 6H9l-5 6 5 6h11zM12 10l4 4M16 10l-4 4"), "Erase")}}}
<button class="wide primary" type="submit">Type</button>
</form>
{{{B(RemoteButton.Desk, "wide desk", "Exit to desktop", "Exit to desktop")}}}
<p id="msg" class="message" role="status"></p>
</main>
<script>
const s=document.getElementById('status'),m=document.getElementById('msg'),v=document.getElementById('volume');let t=0;
function vol(j){if(j)v.classList.toggle('hidden',!j.volume);}
function say(text,bad){m.className='message'+(bad?' bad':'');m.textContent=text||'';clearTimeout(t);if(text)t=setTimeout(()=>{m.textContent='';},3000);}
async function post(url,body){try{const r=await fetch(url,{method:'POST',headers:{'Content-Type':'application/json','X-Maru-Remote':'1'},body:JSON.stringify(body)});
if(r.status===401){location.replace('/');return;}const j=await r.json();vol(j);s.textContent=j.shell?'Connected':{{{Js(NotOnTv)}}};s.className='status'+(j.shell?'':' off');say(j.ok?'':j.message,!j.ok);}
catch(_){s.textContent='Not connected';s.className='status off';}}
function press(b){if(navigator.vibrate)navigator.vibrate({{{T.PhoneRemote.PressBuzzMs}}});post('/api/press',{button:b});}
document.querySelectorAll('button[data-b]').forEach(el=>{let h=0,r=0;const b=el.dataset.b,rep=el.hasAttribute('data-repeat');
const stop=()=>{clearTimeout(h);clearInterval(r);el.classList.remove('held');};
el.addEventListener('pointerdown',e=>{e.preventDefault();el.classList.add('held');press(b);if(rep)h=setTimeout(()=>{r=setInterval(()=>press(b),{{{every}}});},{{{delay}}});});
['pointerup','pointerleave','pointercancel'].forEach(n=>el.addEventListener(n,stop));
el.addEventListener('click',e=>e.preventDefault());});
document.getElementById('type').addEventListener('submit',e=>{e.preventDefault();const i=document.getElementById('text');if(!i.value)return;post('/api/text',{text:i.value});i.value='';});
fetch('/api/state',{headers:{'X-Maru-Remote':'1'}}).then(r=>r.status===401?location.replace('/'):r.json()).then(j=>{vol(j);if(j&&!j.shell){s.textContent={{{Js(NotOnTv)}}};s.className='status off';}}).catch(()=>{});
</script>
""");
    }

    private static string Document(string title, string accentHex, string body) => $"""
<!doctype html>
<html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<meta name="color-scheme" content="dark"><meta name="theme-color" content="{T.Colors.BgBase.Hex}">
<meta name="referrer" content="no-referrer">
<title>{Html(title)}</title>
<style>{Css(accentHex)}</style>
</head><body>
{body}
</body></html>
""";

    /// <summary>Text made safe inside HTML.</summary>
    public static string Html(string s) => System.Net.WebUtility.HtmlEncode(s);

    /// <summary>A JavaScript string literal (quotes and angle brackets escaped).</summary>
    public static string Js(string s) => "\"" + System.Text.Encodings.Web.JavaScriptEncoder.Default.Encode(s) + "\"";
}
