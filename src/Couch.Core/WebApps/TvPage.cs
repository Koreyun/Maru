namespace Couch.Core.WebApps;

/// <summary>
/// A site opened as a TV opens it (YouTube's youtube.com/tv). Edge has its own list of what to
/// call itself on some sites and YouTube is on it: there it ignores --user-agent (seen with Edge
/// 160, December 2026), and YouTube sends it to the desktop site. So Edge starts on an empty dark
/// page, is told over its DevTools pipe what to call itself, and only then goes to the address.
/// The pipe belongs to Maru alone (no port is opened), and Edge closes by itself when it ends.
/// </summary>
public sealed record TvPage
{
    public required string Url { get; init; }

    public required string UserAgent { get; init; }

    /// <summary>Runs in the page before its own scripts; null: nothing is added.</summary>
    public string? Script { get; init; }

    /// <summary>What Edge shows until the site is asked for: an empty page in YouTube's own dark grey, so nothing flashes white.</summary>
    public const string StartPage = "data:text/html,<body%20style=background:%230f0f0f>";

    /// <summary>The TV page for this app and these settings, or null when it opens as any other site.</summary>
    /// <param name="holdPicture">Add <see cref="PictureHoldScript"/>: the sound may go through the surround router (setting SurroundAiSplit).</param>
    public static TvPage? For(WebApp app, bool tvUserAgent, bool fullPicture, bool holdPicture = false) => !app.WantsTvUserAgent || !tvUserAgent ? null : new TvPage
    {
        Url = app.Url,
        UserAgent = EdgeLaunch.TvUserAgent,
        Script = (fullPicture, holdPicture) switch
        {
            (true, true) => PictureScript + "\n" + PictureHoldScript,
            (true, false) => PictureScript,
            (false, true) => PictureHoldScript,
            _ => null,
        },
    };

    /// <summary>What Maru sets in the page to hold the picture back, in milliseconds (<see cref="HoldExpression"/>).</summary>
    public const string HoldName = "__maruPictureHold";

    /// <summary>The longest hold the page takes; more is cut to this.</summary>
    public const int MostHoldMs = 1000;

    /// <summary>The expression that sets the hold in the page and answers what the page is doing ("off", "holding 210 ms, 13 frames", ...).</summary>
    public static string HoldExpression(int ms) => $"(window.{HoldName} = {Math.Clamp(ms, 0, MostHoldMs)}, window.{HoldName}State || 'not on this page')";

    /// <summary>
    /// Holds YouTube's picture back while its sound goes through the surround router, which plays
    /// it later than the TV would (Core VoiceUpmix, setting SurroundLipSyncMs). A browser has no way
    /// to delay its own picture, so this copies each new frame of the video as it is shown, keeps the
    /// copies for the hold, and draws them on a canvas laid over the video, which is made see-through
    /// (still playing). Copies are made (createImageBitmap), never the decoder's own frames, which
    /// would starve it. Maru sets the hold (<see cref="HoldName"/>); at 0 the canvas goes and the video
    /// shows as before. Anything that goes wrong also puts the video back. YouTube's own menus and
    /// buttons are not held; the picture is drawn without HDR.
    /// </summary>
    public const string PictureHoldScript = """
        (() => {
          if (location.hostname !== 'www.youtube.com' || !window.createImageBitmap) return;
          let hold = 0, state = 'off', video = null, canvas = null, ctx = null, queue = [], shown = null, broken = false, wanted = 0;
          Object.defineProperty(window, '__maruPictureHold', {
            get: () => hold,
            set: v => { hold = Math.max(0, Math.min(1000, Number(v) || 0)); },
          });
          Object.defineProperty(window, '__maruPictureHoldState', { get: () => state });
          const drop = () => { for (const q of queue) q.image.then(b => b && b.close()); queue = []; };
          const show = () => {
            if (canvas) { canvas.remove(); canvas = null; ctx = null; }
            if (video) video.style.opacity = '';
            if (shown) { shown.close(); shown = null; }
            drop();
          };
          const watch = v => {
            if (video === v) return;
            show();
            video = v;
            v.addEventListener('seeking', drop);
            const grab = () => {
              if (video !== v) return;
              if (hold > 0 && !broken) {
                const at = performance.now();
                queue.push({ due: at + hold, image: createImageBitmap(v).catch(e => { broken = true; state = 'stopped: ' + e.message; return null; }) });
                while (queue.length > 120) queue.shift().image.then(b => b && b.close());
              }
              v.requestVideoFrameCallback(grab);
            };
            if (v.requestVideoFrameCallback) v.requestVideoFrameCallback(grab); else { broken = true; state = 'stopped: no frame callbacks'; }
          };
          const draw = async () => {
            try {
              const v = document.querySelector('video.html5-main-video') || document.querySelector('video');
              if (v) watch(v);
              if (hold === 0 || broken || !video) {
                if (canvas || queue.length) show();
                if (!broken) state = 'off';
                return;
              }
              if (!canvas) {
                canvas = document.createElement('canvas');
                canvas.style.pointerEvents = 'none';
                ctx = canvas.getContext('2d', { alpha: false, desynchronized: true });
              }
              if (canvas.parentNode !== video.parentNode || canvas.previousSibling !== video) video.after(canvas);
              for (const p of ['position', 'left', 'top', 'width', 'height', 'transform', 'zIndex']) if (canvas.style[p] !== video.style[p]) canvas.style[p] = video.style[p];
              if (!video.style.position) canvas.style.position = 'absolute';
              if (!video.style.width) {
                // Laid out by YouTube's style sheet rather than on the element: take where it is.
                canvas.style.left = video.offsetLeft + 'px'; canvas.style.top = video.offsetTop + 'px';
                canvas.style.width = video.offsetWidth + 'px'; canvas.style.height = video.offsetHeight + 'px';
              }
              const now = performance.now();
              while (queue.length && queue[0].due <= now) {
                const image = await queue.shift().image;
                if (!image) continue;
                if (shown) shown.close();
                shown = image;
              }
              if (shown && canvas) {
                if (canvas.width !== shown.width || canvas.height !== shown.height) { canvas.width = shown.width; canvas.height = shown.height; }
                ctx.drawImage(shown, 0, 0);
                // The video goes see-through only once its held copy is there to take its place.
                if (video.style.opacity !== '0') video.style.opacity = '0';
              }
              state = `holding ${hold} ms, ${queue.length} frames waiting`;
            } catch (e) {
              broken = true;
              state = 'stopped: ' + e.message;
              show();
            } finally {
              requestAnimationFrame(draw);
            }
          };
          requestAnimationFrame(draw);
        })();
        """;

    /// <summary>
    /// YouTube's TV page asks the player what it can show with a TV's extra questions (width,
    /// height, framerate, eotf...), some of them impossible on purpose (width=99999). A desktop
    /// browser ignores those words and says yes to everything, so YouTube stops believing it and
    /// plays 720p. This answers them truthfully: up to 4K at 60 frames a second, and HDR only
    /// while the screen is in HDR. What Edge itself says no to stays no.
    /// </summary>
    public const string PictureScript = """
        (() => {
          if (!window.MediaSource || location.hostname !== 'www.youtube.com') return;
          const edge = MediaSource.isTypeSupported.bind(MediaSource);
          const number = (type, key) => {
            const m = new RegExp('[;\\s]' + key + '="?([\\d.]+)').exec(type);
            return m ? +m[1] : 0;
          };
          const hdrScreen = () => matchMedia('(dynamic-range: high)').matches;
          MediaSource.isTypeSupported = type => {
            if (!edge(type)) return false;
            type = String(type);
            if (number(type, 'width') > 3840 || number(type, 'height') > 2160) return false;
            if (number(type, 'framerate') > 60 || number(type, 'bitrate') > 60000000 || number(type, 'channels') > 8) return false;
            if (/cryptoblockformat=/.test(type)) return false;
            const texture = /decode-to-texture="?([\w-]+)/.exec(type);
            if (texture && texture[1] !== 'true' && texture[1] !== 'false') return false;
            const eotf = /eotf="?([\w-]+)/.exec(type);
            if (eotf && !['bt709', 'smpte2084', 'arib-std-b67'].includes(eotf[1])) return false;
            const hdr = (eotf && eotf[1] !== 'bt709') || /vp09\.02\.|av01\.[^;"]*\.09\.(16|18)\./.test(type);
            return !hdr || hdrScreen();
          };
        })();
        """;
}
