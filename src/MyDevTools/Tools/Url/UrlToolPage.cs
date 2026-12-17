using System.Net;

namespace MyDevTools.Tools;

public sealed class UrlToolPage : IToolPage
{
    public string Title => "URL 编解码";
    public Color Accent => Theme.AccentUrl;
    public Color AccentLight => Theme.AccentUrlLight;

    public Control CreateView() => new UrlView();

    private sealed class UrlView : UserControl
    {
        private readonly RichTextBox _input;
        private readonly RichTextBox _output;
        private readonly RadioButton _componentMode;
        private readonly RadioButton _formMode;

        public UrlView()
        {
            _input = Ui.MultilineBox(wordWrap: true);
            Ui.OnPaste(_input, Decode);
            _output = Ui.MultilineBox(readOnly: true, wordWrap: true);
            _componentMode = new RadioButton
            {
                Text = "URI 组件 (%20)",
                AutoSize = false,
                Height = 32,
                Width = TextRenderer.MeasureText("URI 组件 (%20)", Theme.UiFont).Width + 24,
                Checked = true,
                ForeColor = Theme.Text,
                Margin = new Padding(2, 0, 0, 0),
            };
            _formMode = new RadioButton
            {
                Text = "表单 (+)",
                AutoSize = false,
                Height = 32,
                Width = TextRenderer.MeasureText("表单 (+)", Theme.UiFont).Width + 24,
                ForeColor = Theme.Text,
                Margin = new Padding(2, 0, 0, 0),
            };

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            var inputPanel = Ui.Surface(_input);
            inputPanel.Margin = new Padding(0, 0, 0, 6);
            var outputPanel = Ui.Surface(_output);
            outputPanel.Margin = new Padding(0, 6, 0, 0);
            layout.Controls.Add(inputPanel, 0, 0);
            layout.Controls.Add(outputPanel, 0, 1);

            var toolbar = Ui.Toolbar(
                Ui.Caption("模式:"),
                _componentMode,
                _formMode,
                Ui.Button("解码", Decode, primary: true, accent: Theme.AccentUrl),
                Ui.Button("编码", Encode, accent: Theme.AccentUrl),
                Ui.Button("复制", () => Ui.Copy(_output.Text), accent: Theme.AccentUrl),
                Ui.Button("清空", ClearAll, accent: Theme.AccentUrl));

            Controls.Add(layout);
            Controls.Add(toolbar);
        }

        private void Encode()
        {
            var text = _input.Text;
            _output.Text = _formMode.Checked ? WebUtility.UrlEncode(text) : Uri.EscapeDataString(text);
        }

        private void Decode()
        {
            var text = _input.Text;
            _output.Text = _formMode.Checked ? WebUtility.UrlDecode(text) : Uri.UnescapeDataString(text);
        }

        private void ClearAll()
        {
            _input.Clear();
            _output.Clear();
        }
    }
}
