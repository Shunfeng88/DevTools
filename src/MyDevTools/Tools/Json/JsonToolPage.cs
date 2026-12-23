using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MyDevTools.Tools;

public sealed class JsonToolPage : IToolPage
{
    public string Title => "JSON";
    public Color Accent => Theme.AccentJson;
    public Color AccentLight => Theme.AccentJsonLight;

    public Control CreateView() => new JsonView();

    private sealed class JsonView : UserControl
    {
        private readonly RichTextBox _input;
        private readonly RichTextBox _output;
        private readonly TreeView _tree;
        private readonly RoundButton _treeButton;
        private readonly RoundButton _textButton;
        private readonly FlowLayoutPanel _findBar;
        private readonly InputField _findBox;
        private readonly Label _findInfo;
        private readonly Label _status;
        private string? _pendingText;
        private string _findQuery = string.Empty;
        private bool _showTree = true;

        public JsonView()
        {
            _input = Ui.MultilineBox(wordWrap: true);
            Ui.OnPaste(_input, () => FormatOrMinify("格式化成功", indented: true, showTree: true));
            _output = Ui.MultilineBox(readOnly: true, wordWrap: true);
            _output.HideSelection = false;
            _tree = new TreeView
            {
                Dock = DockStyle.Fill,
                Font = Theme.MonoFont,
                HideSelection = false,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Surface,
                ShowLines = false,
                ItemHeight = 24,
                DrawMode = TreeViewDrawMode.OwnerDrawText,
            };
            _tree.DrawNode += DrawTreeNode;
            _treeButton = MakeViewButton("树形", () => SwitchResultView(true));
            _textButton = MakeViewButton("文本", () => SwitchResultView(false));
            var viewBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = false,
                Margin = Padding.Empty,
                Padding = new Padding(0, 0, 0, 6),
            };
            viewBar.Controls.Add(_treeButton);
            viewBar.Controls.Add(_textButton);

            _findBox = new InputField(180);
            _findBox.PlaceholderText = "查找内容";
            _findBox.TextChanged += (_, _) => OnFindQueryChanged();
            _findBox.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    RunFind(!e.Shift);
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.SuppressKeyPress = true;
                    HideFindBar();
                }
            };
            _findInfo = new Label
            {
                AutoSize = true,
                ForeColor = Theme.SubText,
                Margin = new Padding(2, 8, 4, 0),
            };
            _findBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = false,
                Visible = false,
                Margin = Padding.Empty,
                Padding = new Padding(0, 0, 0, 6),
            };
            _findBar.Controls.Add(_findBox);
            _findBar.Controls.Add(_findInfo);
            _findBar.Controls.Add(Ui.Button("上一个", () => RunFind(false), accent: Theme.AccentJson));
            _findBar.Controls.Add(Ui.Button("下一个", () => RunFind(true), accent: Theme.AccentJson));
            _findBar.Controls.Add(Ui.Button("×", HideFindBar, accent: Theme.AccentJson));

            var viewHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            viewHost.Controls.Add(_tree);
            viewHost.Controls.Add(_output);
            var resultHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
            resultHost.Controls.Add(viewHost);
            resultHost.Controls.Add(_findBar);
            resultHost.Controls.Add(viewBar);
            _status = Ui.StatusLabel();

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            var inputPanel = Ui.Surface(_input);
            inputPanel.Margin = new Padding(0, 0, 6, 0);
            var outputPanel = Ui.Surface(resultHost);
            outputPanel.Margin = new Padding(6, 0, 0, 0);
            layout.Controls.Add(inputPanel, 0, 0);
            layout.Controls.Add(outputPanel, 1, 0);

            var toolbar = Ui.Toolbar(
                Ui.Button("格式化校验", () => FormatOrMinify("格式化成功", indented: true, showTree: true), primary: true, accent: Theme.AccentJson),
                Ui.Button("压缩", () => FormatOrMinify("压缩成功", indented: false, showTree: false), accent: Theme.AccentJson),
                Ui.Button("转义", () => EscapeText(escape: true), accent: Theme.AccentJson),
                Ui.Button("去除转义", () => EscapeText(escape: false), accent: Theme.AccentJson),
                Ui.Button("Unicode转中文", UnicodeToChinese, accent: Theme.AccentJson),
                Ui.Button("中文转Unicode", ChineseToUnicode, accent: Theme.AccentJson),
                Ui.Button("复制", CopyResult, accent: Theme.AccentJson),
                Ui.Button("清空", ClearAll, accent: Theme.AccentJson));

            Controls.Add(layout);
            Controls.Add(toolbar);
            Controls.Add(_status);
            SwitchResultView(true);
            SetStatus("粘贴 JSON 后点「格式化校验」", false);
        }

        private void SwitchResultView(bool showTree)
        {
            if (!showTree)
            {
                EnsureTextOutput();
            }
            _tree.Visible = showTree;
            _output.Visible = !showTree;
            _treeButton.NormalBack = showTree ? Theme.AccentJsonLight : Theme.Surface;
            _treeButton.ForeColor = showTree ? Theme.AccentJson : Theme.SubText;
            _treeButton.Font = showTree ? Theme.UiBoldFont : Theme.UiFont;
            _treeButton.Invalidate();
            _textButton.NormalBack = showTree ? Theme.Surface : Theme.AccentJsonLight;
            _textButton.ForeColor = showTree ? Theme.SubText : Theme.AccentJson;
            _textButton.Font = showTree ? Theme.UiFont : Theme.UiBoldFont;
            _textButton.Invalidate();
            _showTree = showTree;
            RefreshFind(true);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.F))
            {
                ShowFindBar();
                return true;
            }
            if (keyData == Keys.F3 || keyData == (Keys.Shift | Keys.F3))
            {
                if (_findBar.Visible && _findQuery.Length > 0)
                {
                    RunFind((keyData & Keys.Shift) == 0);
                }
                else
                {
                    ShowFindBar();
                }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ShowFindBar()
        {
            _findBar.Visible = true;
            _findBox.FocusInput();
        }

        private void HideFindBar()
        {
            _findBar.Visible = false;
            _findInfo.Text = string.Empty;
            _findQuery = string.Empty;
            if (_findBox.Text.Length > 0)
            {
                _findBox.Text = string.Empty;
            }
            if (_showTree)
            {
                _tree.SelectedNode = null;
                _tree.Invalidate();
            }
            else
            {
                _output.Select(0, 0);
            }
        }

        private void OnFindQueryChanged()
        {
            var query = _findBox.Text;
            if (query == _findQuery) return;
            _findQuery = query;
            RefreshFind(true);
        }

        private void RefreshFind(bool resetBase)
        {
            if (!_findBar.Visible || _findQuery.Length == 0)
            {
                _findInfo.Text = string.Empty;
                return;
            }
            if (resetBase)
            {
                if (_showTree)
                {
                    _tree.SelectedNode = null;
                }
                else
                {
                    _output.Select(0, 0);
                }
            }
            RunFind(true);
        }

        private void RunFind(bool forward)
        {
            var query = _findQuery;
            if (query.Length == 0)
            {
                _findInfo.Text = string.Empty;
                return;
            }
            if (_showTree)
            {
                FindInTree(query, forward);
            }
            else
            {
                FindInText(query, forward);
            }
        }

        private void FindInTree(string query, bool forward)
        {
            var matches = new List<TreeNode>();
            CollectTreeMatches(_tree.Nodes, query, matches);
            if (matches.Count == 0)
            {
                _findInfo.Text = "无匹配";
                return;
            }
            var current = _tree.SelectedNode == null ? -1 : matches.IndexOf(_tree.SelectedNode);
            int next;
            if (current < 0)
            {
                next = forward ? 0 : matches.Count - 1;
            }
            else
            {
                next = (current + (forward ? 1 : -1) + matches.Count) % matches.Count;
            }
            var node = matches[next];
            var parent = node.Parent;
            while (parent != null)
            {
                parent.Expand();
                parent = parent.Parent;
            }
            _tree.SelectedNode = node;
            node.EnsureVisible();
            _tree.Invalidate();
            _findInfo.Text = $"{next + 1}/{matches.Count}";
        }

        private static void CollectTreeMatches(TreeNodeCollection nodes, string query, List<TreeNode> matches)
        {
            foreach (TreeNode node in nodes)
            {
                if (node.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(node);
                }
                CollectTreeMatches(node.Nodes, query, matches);
            }
        }

        private void FindInText(string query, bool forward)
        {
            if (!_output.IsHandleCreated || _output.TextLength == 0)
            {
                _findInfo.Text = "无匹配";
                return;
            }
            var index = -1;
            if (forward)
            {
                var start = _output.SelectionLength > 0 ? _output.SelectionStart + 1 : _output.SelectionStart;
                if (start < _output.TextLength)
                {
                    index = _output.Find(query, start, RichTextBoxFinds.None);
                }
                if (index < 0)
                {
                    index = _output.Find(query, 0, RichTextBoxFinds.None);
                }
            }
            else
            {
                var start = _output.SelectionStart - 1;
                if (start >= 0)
                {
                    index = _output.Find(query, start, RichTextBoxFinds.Reverse);
                }
                if (index < 0)
                {
                    index = _output.Find(query, _output.TextLength - 1, RichTextBoxFinds.Reverse);
                }
            }
            if (index < 0)
            {
                _findInfo.Text = "无匹配";
                return;
            }
            _findInfo.Text = string.Empty;
            _output.Select(index, query.Length);
            _output.ScrollToCaret();
        }

        private void EnsureTextOutput()
        {
            if (_pendingText == null) return;
            _output.Text = _pendingText;
            _pendingText = null;
            _output.Select(0, 0);
            _output.ScrollToCaret();
        }

        private static RoundButton MakeViewButton(string text, Action onClick)
        {
            var button = new RoundButton
            {
                Text = text,
                Font = Theme.UiFont,
                Cursor = Cursors.Hand,
                Size = new Size(Math.Max(60, TextRenderer.MeasureText(text, Theme.UiFont).Width + 22), 30),
                Margin = new Padding(0, 0, 4, 0),
                HoverBack = Theme.Hover,
                PressedBack = Theme.ButtonPressed,
            };
            button.Click += (_, _) => onClick();
            return button;
        }

        private void FormatOrMinify(string okMessage, bool indented, bool showTree)
        {
            var text = _input.Text;
            if (string.IsNullOrWhiteSpace(text))
            {
                SetStatus("请先输入 JSON", true);
                return;
            }
            try
            {
                using var doc = JsonDocument.Parse(text);
                _pendingText = Serialize(doc.RootElement, indented);
                _tree.BeginUpdate();
                try
                {
                    _tree.Nodes.Clear();
                    _tree.Nodes.Add(BuildNode(doc.RootElement, null));
                    _tree.ExpandAll();
                }
                finally
                {
                    _tree.EndUpdate();
                }
                if (_tree.Nodes.Count > 0)
                {
                    _tree.TopNode = _tree.Nodes[0];
                }
                SwitchResultView(showTree);
                SetStatus(okMessage, false);
            }
            catch (JsonException ex)
            {
                var line = (ex.LineNumber ?? 0) + 1;
                var column = (ex.BytePositionInLine ?? 0) + 1;
                if (indented)
                {
                    _pendingText = FormatLenient(text);
                    _tree.Nodes.Clear();
                    SwitchResultView(false);
                }
                SetStatus($"JSON 解析失败：第 {line} 行，第 {column} 列 —— {ex.Message}", true);
            }
        }

        // 容错格式化：不依赖解析，按括号/逗号/冒号加缩进换行，语法错误时也能看结构
        private static string FormatLenient(string text)
        {
            var sb = new StringBuilder(text.Length * 2);
            var indent = 0;
            var inString = false;
            var escape = false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (inString)
                {
                    sb.Append(c);
                    if (escape)
                    {
                        escape = false;
                    }
                    else if (c == '\\')
                    {
                        escape = true;
                    }
                    else if (c == '"')
                    {
                        inString = false;
                    }
                    continue;
                }
                switch (c)
                {
                    case '"':
                        inString = true;
                        sb.Append(c);
                        break;
                    case '{':
                    case '[':
                    {
                        sb.Append(c);
                        indent++;
                        var j = i + 1;
                        while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                        char close = c == '{' ? '}' : ']';
                        if (j < text.Length && text[j] == close)
                        {
                            sb.Append(close);
                            i = j;
                            indent--;
                        }
                        else
                        {
                            AppendNewLine(sb, indent);
                        }
                        break;
                    }
                    case '}':
                    case ']':
                        indent = Math.Max(0, indent - 1);
                        AppendNewLine(sb, indent);
                        sb.Append(c);
                        break;
                    case ',':
                        sb.Append(',');
                        AppendNewLine(sb, indent);
                        break;
                    case ':':
                        sb.Append(": ");
                        break;
                    default:
                        if (!char.IsWhiteSpace(c))
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            return sb.ToString();
        }

        private static void AppendNewLine(StringBuilder sb, int indent)
        {
            sb.Append("\r\n").Append(' ', indent * 2);
        }

        private static string Serialize(JsonElement root, bool indented)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
            {
                Indented = indented,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }))
            {
                root.WriteTo(writer);
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private readonly record struct NodePart(string Text, Color Color);

        private static TreeNode BuildNode(JsonElement element, string? name)
        {
            var parts = new List<NodePart>();
            if (name != null)
            {
                parts.Add(new NodePart(name + ": ", name.StartsWith('[') ? Theme.SubText : Theme.JsonKey));
            }
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                {
                    parts.Add(new NodePart(element.EnumerateObject().Any() ? "{…}" : "{}", Theme.JsonBracket));
                    var node = MakeNode(parts.ToArray());
                    foreach (var prop in element.EnumerateObject())
                    {
                        node.Nodes.Add(BuildNode(prop.Value, "\"" + prop.Name + "\""));
                    }
                    return node;
                }
                case JsonValueKind.Array:
                {
                    var count = element.GetArrayLength();
                    parts.Add(new NodePart(count == 0 ? "[]" : "[…]", Theme.JsonBracket));
                    if (count > 0)
                    {
                        parts.Add(new NodePart($" {count} rows", Theme.AccentJson));
                    }
                    var node = MakeNode(parts.ToArray());
                    var index = 0;
                    foreach (var item in element.EnumerateArray())
                    {
                        node.Nodes.Add(BuildNode(item, $"[{index++}]"));
                    }
                    return node;
                }
                case JsonValueKind.String:
                    parts.Add(new NodePart(QuoteString(element.GetString() ?? string.Empty), Theme.JsonString));
                    return MakeNode(parts.ToArray());
                case JsonValueKind.Number:
                    parts.Add(new NodePart(element.GetRawText(), Theme.JsonNumber));
                    return MakeNode(parts.ToArray());
                case JsonValueKind.True:
                case JsonValueKind.False:
                    parts.Add(new NodePart(element.GetRawText(), Theme.JsonKeyword));
                    return MakeNode(parts.ToArray());
                case JsonValueKind.Null:
                    parts.Add(new NodePart("null", Theme.SubText));
                    return MakeNode(parts.ToArray());
                default:
                    parts.Add(new NodePart(element.GetRawText(), Theme.Text));
                    return MakeNode(parts.ToArray());
            }
        }

        // Text 为完整拼接文本（供滚动宽度计算），Tag 为带颜色的分段数组
        private static TreeNode MakeNode(NodePart[] parts)
        {
            var text = string.Concat(parts.Select(p => p.Text));
            return new TreeNode(text) { Tag = parts };
        }

        private void DrawTreeNode(object? sender, DrawTreeNodeEventArgs e)
        {
            var node = e.Node;
            if (node == null) return;
            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            NodePart[] parts = node.Tag as NodePart[] ?? [new NodePart(node.Text, Theme.Text)];
            var widths = new int[parts.Length];
            var total = 0;
            var textHeight = 0;
            for (var i = 0; i < parts.Length; i++)
            {
                var size = TextRenderer.MeasureText(e.Graphics, parts[i].Text, _tree.Font, new Size(int.MaxValue, int.MaxValue), flags);
                widths[i] = size.Width;
                total += size.Width;
                textHeight = Math.Max(textHeight, size.Height);
            }
            var rowRect = new Rectangle(e.Bounds.X, e.Bounds.Y, total, e.Bounds.Height);
            using (var bg = new SolidBrush(node == _tree.SelectedNode ? Theme.AccentJsonLight : Theme.Surface))
            {
                e.Graphics.FillRectangle(bg, rowRect);
            }
            var textY = e.Bounds.Y + (e.Bounds.Height - textHeight) / 2;
            var x = e.Bounds.X;
            for (var i = 0; i < parts.Length; i++)
            {
                TextRenderer.DrawText(e.Graphics, parts[i].Text, _tree.Font, new Point(x, textY), parts[i].Color, flags);
                x += widths[i];
            }
        }

        private static string QuoteString(string value)
        {
            var sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            foreach (var c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: sb.Append(c); break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        private void EscapeText(bool escape)
        {
            var text = _input.Text;
            if (text.Length == 0)
            {
                SetStatus("请先输入内容", true);
                return;
            }
            _output.Text = escape ? Escape(text) : Unescape(text);
            _pendingText = null;
            SwitchResultView(false);
            SetStatus(escape ? "转义完成" : "去除转义完成", false);
        }

        private static string Escape(string text)
        {
            var sb = new StringBuilder(text.Length + 16);
            foreach (var c in text)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        private static string Unescape(string text)
        {
            var sb = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c != '\\' || i + 1 >= text.Length)
                {
                    sb.Append(c);
                    continue;
                }
                var next = text[++i];
                switch (next)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case '\\': sb.Append('\\'); break;
                    case '"': sb.Append('"'); break;
                    case '/': sb.Append('/'); break;
                    case 'u' when i + 4 < text.Length:
                        if (int.TryParse(text.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                        {
                            sb.Append((char)code);
                            i += 4;
                        }
                        else
                        {
                            sb.Append("\\u");
                        }
                        break;
                    default:
                        sb.Append('\\').Append(next);
                        break;
                }
            }
            return sb.ToString();
        }

        private void UnicodeToChinese()
        {
            var text = _input.Text;
            if (text.Length == 0)
            {
                SetStatus("请先输入内容", true);
                return;
            }
            _output.Text = Regex.Replace(text, @"\\u([0-9a-fA-F]{4})",
                m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
            _pendingText = null;
            SwitchResultView(false);
            SetStatus("Unicode 转中文完成", false);
        }

        private void ChineseToUnicode()
        {
            var text = _input.Text;
            if (text.Length == 0)
            {
                SetStatus("请先输入内容", true);
                return;
            }
            var sb = new StringBuilder(text.Length * 6);
            foreach (var c in text)
            {
                if (c > 0x7F)
                {
                    sb.Append("\\u").Append(((int)c).ToString("x4"));
                }
                else
                {
                    sb.Append(c);
                }
            }
            _output.Text = sb.ToString();
            _pendingText = null;
            SwitchResultView(false);
            SetStatus("中文转 Unicode 完成", false);
        }

        private void CopyResult()
        {
            var text = _pendingText ?? _output.Text;
            if (string.IsNullOrEmpty(text))
            {
                SetStatus("没有可复制的结果", true);
                return;
            }
            Ui.Copy(text);
            SetStatus("已复制结果", false);
        }

        private void ClearAll()
        {
            _input.Clear();
            _output.Clear();
            _pendingText = null;
            _tree.Nodes.Clear();
            SetStatus(string.Empty, false);
        }

        private void SetStatus(string text, bool isError)
        {
            _status.Text = text;
            _status.ForeColor = isError ? Theme.Error : Theme.AccentJson;
        }
    }
}
