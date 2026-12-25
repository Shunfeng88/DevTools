namespace MyDevTools.Tools;

internal static class Theme
{
    public static readonly Color Back = Color.FromArgb(245, 246, 249);
    public static readonly Color Surface = Color.White;
    public static readonly Color Border = Color.FromArgb(230, 234, 240);
    public static readonly Color Hover = Color.FromArgb(241, 243, 247);
    public static readonly Color FieldBack = Color.FromArgb(240, 243, 247);
    public static readonly Color Text = Color.FromArgb(31, 41, 55);
    public static readonly Color SubText = Color.FromArgb(138, 148, 166);
    public static readonly Color Error = Color.FromArgb(192, 57, 43);
    public static readonly Color ButtonPressed = Color.FromArgb(224, 228, 235);

    public static readonly Color Accent = Color.FromArgb(47, 111, 237);
    public static readonly Color AccentLight = Color.FromArgb(232, 240, 254);
    public static readonly Color AccentCronLight = Color.FromArgb(227, 246, 238);
    public static readonly Color AccentTime = Color.FromArgb(217, 122, 11);
    public static readonly Color AccentTimeLight = Color.FromArgb(253, 241, 224);
    public static readonly Color AccentUrl = Color.FromArgb(124, 92, 224);
    public static readonly Color AccentUrlLight = Color.FromArgb(239, 234, 252);

    // 仅用于输出区着色
    public static readonly Color AccentJson = Color.FromArgb(47, 111, 237);
    public static readonly Color AccentJsonLight = Color.FromArgb(232, 240, 254);
    public static readonly Color AccentCron = Color.FromArgb(14, 159, 110);
    public static readonly Color JsonKey = Color.FromArgb(37, 99, 235);
    public static readonly Color JsonString = Color.FromArgb(15, 138, 95);
    public static readonly Color JsonNumber = Color.FromArgb(194, 65, 12);
    public static readonly Color JsonKeyword = Color.FromArgb(124, 58, 237);
    public static readonly Color JsonBracket = Color.FromArgb(100, 116, 139);
    public static readonly Color TextSelect = Color.FromArgb(180, 213, 255);

    public static readonly Font UiFont = new("Microsoft YaHei UI", 10.5F);
    public static readonly Font UiBoldFont = new("Microsoft YaHei UI", 10.5F, FontStyle.Bold);
    public static readonly Font MonoFont = new("Consolas", 10.5F);

    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * t),
        (int)(a.G + (b.G - a.G) * t),
        (int)(a.B + (b.B - a.B) * t));
}
