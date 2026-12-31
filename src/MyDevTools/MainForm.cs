using System.ComponentModel;
using System.Drawing.Drawing2D;
using MyDevTools.Tools;

namespace MyDevTools;

public sealed class MainForm : Form
{
    private readonly NavBar _nav;
    private readonly Panel _content;
    private readonly List<Control?> _views;
    private int _currentIndex;

    public MainForm()
    {
        Text = "MyDevTools";
        StartPosition = FormStartPosition.CenterScreen;
        using (var iconStream = typeof(MainForm).Assembly.GetManifestResourceStream("MyDevTools.app.ico"))
        {
            if (iconStream != null) Icon = new Icon(iconStream);
        }
        BackColor = Theme.Back;
        ClientSize = new Size(1024, 680);
        MinimumSize = new Size(780, 520);

        _nav = new NavBar();
        _nav.SetItems(ToolCatalog.Pages);
        _nav.SelectedIndexChanged += (_, _) => ShowPage(_nav.SelectedIndex);

        // 工具页按需创建：只构造当前要显示的页，其余在首次切换到时再建
        _views = new List<Control?>(new Control?[ToolCatalog.Pages.Count]);
        _content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back };
        Controls.Add(_content);
        Controls.Add(_nav);

        LoadWindowState();
        var savedPage = LoadSelectedPage();
        if (savedPage > 0) _nav.SelectedIndex = savedPage;
        else ShowPage(0);
        Shown += (_, _) => FocusCurrentInput();
        FormClosing += (_, _) => SaveBounds();
    }

    private void ShowPage(int index)
    {
        _currentIndex = index;
        for (var i = 0; i < _views.Count; i++)
        {
            if (_views[i] is { } view)
            {
                view.Visible = i == index;
            }
        }
        if (_views[index] == null)
        {
            var created = ToolCatalog.Pages[index].CreateView();
            created.Dock = DockStyle.Fill;
            created.Padding = new Padding(16, 10, 16, 8);
            created.BackColor = Theme.Back;
            _views[index] = created;
            _content.Controls.Add(created);
            created.Visible = true;
        }
        FocusCurrentInput();
    }

    private void FocusCurrentInput()
    {
        if (!IsHandleCreated || _currentIndex < 0 || _currentIndex >= _views.Count) return;
        if (_views[_currentIndex] is not { } view) return;
        BeginInvoke(() =>
        {
            var input = FindEditableTextBox(view);
            if (input == null) return;
            input.Focus();
            input.SelectAll();
        });
    }

    private static TextBox? FindEditableTextBox(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (child is TextBox { ReadOnly: false } box) return box;
            var nested = FindEditableTextBox(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private static string StateFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyDevTools", "window.txt");

    private void LoadWindowState()
    {
        StartPosition = FormStartPosition.CenterScreen;
        try
        {
            if (!File.Exists(StateFile)) return;
            var parts = File.ReadAllText(StateFile).Split(';');
            if (parts.Length < 5) return;
            if (!int.TryParse(parts[0], out var x) || !int.TryParse(parts[1], out var y)
                || !int.TryParse(parts[2], out var width) || !int.TryParse(parts[3], out var height)) return;
            if (width < MinimumSize.Width || height < MinimumSize.Height) return;
            var bounds = new Rectangle(x, y, width, height);
            if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(bounds))) return;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            if (parts[4] == "1") WindowState = FormWindowState.Maximized;
        }
        catch (Exception)
        {
            // 状态文件损坏时回退默认居中窗口
        }
    }

    private static int LoadSelectedPage()
    {
        try
        {
            if (!File.Exists(StateFile)) return 0;
            var parts = File.ReadAllText(StateFile).Split(';');
            if (parts.Length < 6) return 0;
            var title = parts[5];
            for (var i = 0; i < ToolCatalog.Pages.Count; i++)
            {
                if (ToolCatalog.Pages[i].Title == title) return i;
            }
        }
        catch (Exception)
        {
            // 状态文件损坏时回退第一个页面
        }
        return 0;
    }

    private void SaveBounds()
    {
        try
        {
            var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            var maximized = WindowState == FormWindowState.Maximized ? "1" : "0";
            var pageTitle = _currentIndex >= 0 && _currentIndex < ToolCatalog.Pages.Count ? ToolCatalog.Pages[_currentIndex].Title : "";
            var dir = Path.GetDirectoryName(StateFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(StateFile, $"{bounds.X};{bounds.Y};{bounds.Width};{bounds.Height};{maximized};{pageTitle}");
        }
        catch (Exception)
        {
            // 写入失败不影响退出
        }
    }

    private sealed class NavBar : Control
    {
        private readonly List<IToolPage> _items = new();
        private readonly List<Rectangle> _itemRects = new();
        private int _selectedIndex;
        private int _hoverIndex = -1;

        public event EventHandler? SelectedIndexChanged;

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int SelectedIndex
        {
            get => _selectedIndex;
            set
            {
                if (value < 0 || value >= _items.Count || value == _selectedIndex) return;
                _selectedIndex = value;
                Invalidate();
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public NavBar()
        {
            Dock = DockStyle.Top;
            Height = 50;
            BackColor = Theme.Surface;
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        public void SetItems(IEnumerable<IToolPage> items)
        {
            _items.Clear();
            _items.AddRange(items);
            LayoutItems();
            Invalidate();
        }

        private void LayoutItems()
        {
            _itemRects.Clear();
            var x = 14;
            const int top = 9;
            const int height = 32;
            const int gap = 6;
            const int padX = 16;
            foreach (var item in _items)
            {
                var width = TextRenderer.MeasureText(item.Title, Theme.UiFont).Width + padX * 2;
                _itemRects.Add(new Rectangle(x, top, width, height));
                x += width + gap;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            for (var i = 0; i < _itemRects.Count; i++)
            {
                var rect = _itemRects[i];
                var item = _items[i];
                var selected = i == _selectedIndex;
                if (selected || i == _hoverIndex)
                {
                    using var path = Ui.RoundedRect(rect, 8);
                    using var brush = new SolidBrush(selected ? item.AccentLight : Theme.Hover);
                    e.Graphics.FillPath(brush, path);
                }
                TextRenderer.DrawText(e.Graphics, item.Title, selected ? Theme.UiBoldFont : Theme.UiFont, rect,
                    selected ? item.Accent : Theme.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            using var line = new Pen(Theme.Border);
            e.Graphics.DrawLine(line, 0, Height - 1, Width, Height - 1);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var index = HitTest(e.Location);
            if (index == _hoverIndex) return;
            _hoverIndex = index;
            Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIndex == -1) return;
            _hoverIndex = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            var index = HitTest(e.Location);
            if (index >= 0) SelectedIndex = index;
        }

        private int HitTest(Point point)
        {
            for (var i = 0; i < _itemRects.Count; i++)
            {
                if (_itemRects[i].Contains(point)) return i;
            }
            return -1;
        }
    }
}
