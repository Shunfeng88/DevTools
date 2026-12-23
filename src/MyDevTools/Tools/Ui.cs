using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MyDevTools.Tools;

internal static class Ui
{
    public static RichTextBox MultilineBox(bool readOnly = false, bool allowScrollBars = true, bool wordWrap = false)
    {
        var box = new PasteAwareRichTextBox
        {
            DetectUrls = false,
            Dock = DockStyle.Fill,
            Font = Theme.MonoFont,
            // 滚动条样式一次定型，之后不再修改 ScrollBars 属性（会重建句柄），显隐交给 ShowScrollBar
            ScrollBars = allowScrollBars
                ? (wordWrap ? RichTextBoxScrollBars.Vertical : RichTextBoxScrollBars.Both)
                : RichTextBoxScrollBars.None,
            WordWrap = wordWrap,
            BorderStyle = BorderStyle.None,
            ReadOnly = readOnly,
            BackColor = Theme.Surface,
            ForeColor = Theme.Text,
            Margin = Padding.Empty,
        };
        if (allowScrollBars)
        {
            box.TextChanged += (_, _) => ScheduleScrollBarsUpdate(box);
            box.Leave += (_, _) => ScheduleScrollBarsUpdate(box);
            box.ClientSizeChanged += (_, _) => ScheduleScrollBarsUpdate(box);
            box.VisibleChanged += (_, _) => ScheduleScrollBarsUpdate(box);
            box.HandleCreated += (_, _) => ScheduleScrollBarsUpdate(box);
        }
        return box;
    }

    private static void ScheduleScrollBarsUpdate(RichTextBox box)
    {
        if (!box.IsHandleCreated || box.IsDisposed) return;
        var rich = box as PasteAwareRichTextBox;
        if (rich != null)
        {
            if (rich.ScrollBarsUpdatePending) return;
            rich.ScrollBarsUpdatePending = true;
        }
        try
        {
            box.BeginInvoke(() =>
            {
                if (rich != null) rich.ScrollBarsUpdatePending = false;
                UpdateScrollBars(box);
            });
        }
        catch (InvalidOperationException)
        {
            if (rich != null) rich.ScrollBarsUpdatePending = false;
        }
    }

    private static void UpdateScrollBars(RichTextBox box)
    {
        if (!box.IsHandleCreated || box.IsDisposed || !box.Visible) return;
        var client = box.ClientSize;
        if (client.Width <= 0 || client.Height <= 0) return;
        var lineHeight = TextRenderer.MeasureText("Ag", box.Font).Height;
        bool needV;
        var needH = false;
        if (box.WordWrap)
        {
            if (box.TextLength == 0)
            {
                needV = false;
            }
            else
            {
                var last = box.GetPositionFromCharIndex(box.TextLength - 1);
                needV = last.Y + lineHeight + 2 > client.Height;
            }
        }
        else
        {
            var lineCount = box.TextLength == 0 ? 0 : box.GetLineFromCharIndex(box.TextLength - 1) + 1;
            var neededHeight = lineCount * (lineHeight + 2);
            var maxChars = 0;
            var current = 0;
            foreach (var c in box.Text)
            {
                if (c == '\n')
                {
                    if (current > maxChars) maxChars = current;
                    current = 0;
                }
                else if (c != '\r')
                {
                    current++;
                }
            }
            if (current > maxChars) maxChars = current;
            var charWidth = TextRenderer.MeasureText("0000000000", box.Font).Width / 10.0;
            var neededWidth = (int)(maxChars * charWidth) + 6;
            needV = neededHeight > client.Height;
            needH = neededWidth > client.Width;
        }
        ShowScrollBar(box.Handle, SbVert, needV);
        ShowScrollBar(box.Handle, SbHorz, needH);
    }

    private const int SbHorz = 0;
    private const int SbVert = 1;

    [DllImport("user32.dll")]
    private static extern bool ShowScrollBar(IntPtr hWnd, int wBar, bool bShow);

    public static void OnPaste(TextBoxBase box, Action action)
    {
        if (box is PasteAwareTextBox aware)
        {
            aware.Pasted = action;
        }
        else if (box is PasteAwareRichTextBox rich)
        {
            rich.Pasted = action;
        }
    }

    public static Button Button(string text, Action onClick, bool primary = false, Color? accent = null)
    {
        var accentColor = accent ?? Theme.Accent;
        var button = new RoundButton
        {
            Text = text,
            Font = Theme.UiFont,
            Cursor = Cursors.Hand,
            Size = new Size(Math.Max(72, TextRenderer.MeasureText(text, Theme.UiFont).Width + 24), 32),
            Margin = new Padding(0, 0, 6, 0),
        };
        if (primary)
        {
            button.NormalBack = accentColor;
            button.HoverBack = Theme.Mix(accentColor, Color.White, 0.12);
            button.PressedBack = Theme.Mix(accentColor, Color.Black, 0.15);
            button.ForeColor = Color.White;
            button.BorderColor = Color.Transparent;
        }
        else
        {
            button.NormalBack = Theme.Surface;
            button.HoverBack = accent.HasValue ? Theme.Mix(accentColor, Color.White, 0.88) : Theme.AccentLight;
            button.PressedBack = accent.HasValue ? Theme.Mix(accentColor, Color.White, 0.76) : Theme.ButtonPressed;
            button.ForeColor = Theme.Text;
            button.BorderColor = Theme.Border;
        }
        button.Click += (_, _) => onClick();
        return button;
    }

    public static Label Caption(string text) => new()
    {
        Text = text,
        AutoSize = false,
        Height = 32,
        Width = TextRenderer.MeasureText(text, Theme.UiFont).Width + 4,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Theme.SubText,
        Margin = new Padding(4, 0, 0, 0),
    };

    public static Label SectionLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = Theme.SubText,
        Font = Theme.UiFont,
    };

    public static FlowLayoutPanel Toolbar(params Control[] controls)
    {
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = new Padding(0, 0, 0, 6),
        };
        bar.Controls.AddRange(controls);
        return bar;
    }

    public static Label StatusLabel() => new()
    {
        Dock = DockStyle.Bottom,
        Height = 24,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Theme.SubText,
        Font = Theme.UiFont,
        Padding = new Padding(4, 0, 0, 0),
    };

    public static Control Surface(Control content, Padding? padding = null)
    {
        content.Dock = DockStyle.Fill;
        var panel = new RoundedPanel { Dock = DockStyle.Fill };
        if (padding.HasValue) panel.Padding = padding.Value;
        panel.Controls.Add(content);
        return panel;
    }

    public static GraphicsPath RoundedRect(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        if (rect.Width <= 0 || rect.Height <= 0) return path;
        var diameter = radius * 2;
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void Copy(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); } catch (ExternalException) { }
    }
}

internal sealed class MouseWheelRedirector : IMessageFilter
{
    private const int WmMouseWheel = 0x020A;

    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != WmMouseWheel) return false;
        if (m.HWnd == IntPtr.Zero) return false;
        var lp = m.LParam.ToInt64();
        var point = new Point(unchecked((short)(lp & 0xFFFF)), unchecked((short)((lp >> 16) & 0xFFFF)));
        var underHwnd = WindowFromPoint(point);
        if (underHwnd == IntPtr.Zero || underHwnd == m.HWnd) return false;
        var target = Control.FromHandle(underHwnd);
        if (target == null) return false;
        if (target is TextBoxBase || target is TreeView)
        {
            SendMessage(underHwnd, WmMouseWheel, m.WParam, m.LParam);
            return true;
        }
        return false;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}

internal sealed class PasteAwareTextBox : TextBox
{
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action? Pasted { get; set; }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        var pasted = Pasted;
        if (m.Msg == 0x0302 && pasted != null && IsHandleCreated)
        {
            BeginInvoke(pasted);
        }
    }
}

internal sealed class PasteAwareRichTextBox : RichTextBox
{
    private const int WmMouseWheel = 0x020A;
    private const int WmPaste = 0x0302;
    private const uint EmGetScrollPos = 0x4DD;
    private const uint EmSetScrollPos = 0x4DE;
    private const double PixelsPerWheelNotch = 60;

    private System.Windows.Forms.Timer? _scrollTimer;
    private double _scrollTarget;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action? Pasted { get; set; }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ScrollBarsUpdatePending { get; set; }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmMouseWheel && (ModifierKeys & Keys.Shift) == 0)
        {
            var delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
            if (delta != 0 && TrySmoothWheel(delta))
            {
                return;
            }
        }
        base.WndProc(ref m);
        var pasted = Pasted;
        if (m.Msg == WmPaste && pasted != null && IsHandleCreated)
        {
            BeginInvoke(pasted);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _scrollTimer?.Dispose();
        }
        base.Dispose(disposing);
    }

    private bool TrySmoothWheel(int delta)
    {
        if (!IsHandleCreated) return false;
        if (_scrollTimer == null || !_scrollTimer.Enabled)
        {
            _scrollTarget = GetScrollY();
        }
        _scrollTarget -= delta / 120.0 * PixelsPerWheelNotch;
        if (_scrollTarget < 0) _scrollTarget = 0;
        if (_scrollTimer == null)
        {
            _scrollTimer = new System.Windows.Forms.Timer { Interval = 15 };
            _scrollTimer.Tick += (_, _) => OnScrollTick();
        }
        if (!_scrollTimer.Enabled) _scrollTimer.Start();
        return true;
    }

    private void OnScrollTick()
    {
        var current = GetScrollY();
        var remaining = _scrollTarget - current;
        if (Math.Abs(remaining) < 1.5)
        {
            _scrollTimer?.Stop();
            return;
        }
        var step = (int)Math.Round(remaining * 0.35);
        if (step == 0) step = Math.Sign(remaining);
        var wanted = Math.Max(0, current + step);
        SetScrollY(wanted);
        var actual = GetScrollY();
        if (actual != wanted)
        {
            _scrollTarget = actual;
        }
        if (Math.Abs(_scrollTarget - actual) < 1)
        {
            _scrollTimer?.Stop();
        }
    }

    private int GetScrollY()
    {
        var pt = new Point32();
        SendMessageRef(Handle, EmGetScrollPos, IntPtr.Zero, ref pt);
        return pt.Y;
    }

    private void SetScrollY(int y)
    {
        var pt = new Point32 { Y = y };
        SendMessageRef(Handle, EmSetScrollPos, IntPtr.Zero, ref pt);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessageRef(IntPtr hWnd, uint msg, IntPtr wParam, ref Point32 pt);
}

internal sealed class RoundButton : Button
{
    private bool _hover;
    private bool _pressed;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int Radius { get; set; } = 6;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Color NormalBack { get; set; } = Theme.Surface;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Color HoverBack { get; set; } = Theme.Hover;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Color PressedBack { get; set; } = Theme.ButtonPressed;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Color BorderColor { get; set; } = Color.Transparent;

    public RoundButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        if (mevent.Button == MouseButtons.Left)
        {
            _pressed = true;
            Invalidate();
        }
        base.OnMouseDown(mevent);
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(mevent);
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        var g = pevent.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Back);
        var bg = !Enabled ? NormalBack : _pressed ? PressedBack : _hover ? HoverBack : NormalBack;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = Ui.RoundedRect(rect, Radius);
        using (var brush = new SolidBrush(bg))
        {
            g.FillPath(brush, path);
        }
        if (BorderColor != Color.Transparent)
        {
            using var pen = new Pen(BorderColor);
            g.DrawPath(pen, path);
        }
        TextRenderer.DrawText(g, Text, Font, rect, Enabled ? ForeColor : Theme.SubText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

internal sealed class InputField : UserControl
{
    private readonly TextBox _box;

    public InputField(int width, bool readOnly = false, Action? onPaste = null)
    {
        BackColor = readOnly ? Theme.FieldBack : Theme.Surface;
        DoubleBuffered = true;
        ResizeRedraw = true;
        _box = new PasteAwareTextBox
        {
            BorderStyle = BorderStyle.None,
            Font = Theme.MonoFont,
            ForeColor = Theme.Text,
            ReadOnly = readOnly,
            BackColor = BackColor,
            Pasted = onPaste,
        };
        Controls.Add(_box);
        Width = width;
        Height = 32;
        Margin = new Padding(0, 0, 6, 0);
        _box.Enter += (_, _) => Invalidate();
        _box.Leave += (_, _) => Invalidate();
        LayoutBox();
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public new string Text
    {
        get => _box.Text;
        set => _box.Text = value;
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string PlaceholderText
    {
        get => _box.PlaceholderText;
        set => _box.PlaceholderText = value;
    }

    public new event KeyEventHandler? KeyDown
    {
        add => _box.KeyDown += value;
        remove => _box.KeyDown -= value;
    }

    public new event EventHandler? TextChanged
    {
        add => _box.TextChanged += value;
        remove => _box.TextChanged -= value;
    }

    public void FocusInput()
    {
        _box.Focus();
        _box.SelectAll();
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        using var path = Ui.RoundedRect(new Rectangle(0, 0, Width, Height), 7);
        Region = new Region(path);
        LayoutBox();
    }

    private void LayoutBox()
    {
        var preferred = _box.PreferredHeight;
        _box.SetBounds(10, Math.Max(0, (Height - preferred) / 2), Math.Max(10, Width - 20), preferred);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_box.ReadOnly) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Ui.RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 7);
        using var pen = new Pen(_box.Focused ? Theme.Accent : Theme.Border);
        e.Graphics.DrawPath(pen, path);
    }
}

internal sealed class RoundedPanel : Panel
{
    public RoundedPanel()
    {
        BackColor = Theme.Surface;
        Padding = new Padding(14, 8, 14, 10);
        DoubleBuffered = true;
        ResizeRedraw = true;
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        using var path = Ui.RoundedRect(new Rectangle(0, 0, Width, Height), 10);
        Region = new Region(path);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Ui.RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 10);
        using var pen = new Pen(Theme.Border);
        e.Graphics.DrawPath(pen, path);
    }
}
