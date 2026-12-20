namespace Couch.Core.Design;

// The phone remote's page and the shelf's ambient previews. docs/DESIGN-SYSTEM.md, "Phone remote" and
// "Ambient previews", explains each; the
// gallery's "Phone remote and previews" page shows the pairing dialog and a preview's dimming.
public static partial class DesignTokens
{
    /// <summary>
    /// The phone remote's web page. It is drawn by a phone's browser, not the shell, so its
    /// lengths are CSS pixels on a phone (about 390 wide), not TV design pixels; its colours,
    /// type family, radii and spacing are the TV's own (Colors, Space, Radius), so it reads as the
    /// same product. RemotePage turns these into the page's CSS variables.
    /// </summary>
    public static class PhoneRemote
    {
        /// <summary>The page's column: never wider than this, centred on bigger screens.</summary>
        public const double PageMaxWidth = 440;

        /// <summary>The D-pad ring's side; its four arrows and A in the middle sit inside it.</summary>
        public const double DpadSide = 264;

        /// <summary>A in the middle of the D-pad.</summary>
        public const double CentreSide = 96;

        /// <summary>The round buttons (B, X, Y, Menu, View, play, skip): a thumb's width (Apple's 44
        /// pt minimum, roomier); five fit across a 390-wide phone.</summary>
        public const double RoundButton = 56;

        /// <summary>The text field, the pairing code's field and the wide buttons.</summary>
        public const double FieldHeight = 56;

        /// <summary>Type on the page, in CSS pixels: body, small and the pairing code's digits.</summary>
        public const double BodySize = 17, SmallSize = 15, TitleSize = 28, CodeSize = 32;

        /// <summary>Held D-pad and skip buttons repeat like the controller's stick
        /// (GamepadNavigator's first delay and interval).</summary>
        public static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(400), RepeatInterval = TimeSpan.FromMilliseconds(110);

        /// <summary>A press's buzz on phones that have one (Android), in milliseconds: felt, never
        /// noticed.</summary>
        public const int PressBuzzMs = 8;

        /// <summary>The pairing dialog on the TV: the code's digits use the Title step (the biggest
        /// that fits beside the QR code), spaced like a ticket number.</summary>
        public const double PairingCodeTracking = 0.04;
    }

    /// <summary>
    /// Ambient previews: a game's Steam micro-trailer (or a film's own -trailer file) playing
    /// quietly behind the top shelf's art once focus has rested on it. Everything here keeps the
    /// preview calm and cheap: it starts late, fades in slowly, is darkened under the shelf's
    /// scrims and decodes small.
    /// </summary>
    public static class Preview
    {
        /// <summary>Focus must rest on one item this long before its preview starts (tvOS's Top Shelf
        /// waits a few seconds too).</summary>
        public static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);

        /// <summary>The preview fading in over the still art (and out, at once, on any move:
        /// <see cref="Motion.Close"/>).</summary>
        public static readonly MotionToken FadeIn = new("PreviewFadeIn", 900, Easing.EaseInOut, "Ambient preview: the trailer fading in behind the shelf's art");

        /// <summary>The preview is darkened by this layer over it, under the shelf's own scrims, so
        /// text and focus stay the brightest things.</summary>
        public static readonly DesignColor Dim = DesignColor.Parse("#66000000");

        /// <summary>Frames are decoded at this width (16:9, so 640 x 360): soft behind the scrims and
        /// cheap to copy each frame.</summary>
        public const int FrameWidth = 640, FrameHeight = 360;

        /// <summary>The most frames a second the shell takes from the preview (micro-trailers are 30;
        /// the rest are dropped).</summary>
        public const int MaxFramesPerSecond = 30;
    }
}
