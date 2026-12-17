using System.Globalization;

namespace MyDevTools.Tools;

public sealed class TimestampToolPage : IToolPage
{
    public string Title => "时间戳";
    public Color Accent => Theme.AccentTime;
    public Color AccentLight => Theme.AccentTimeLight;

    public Control CreateView() => new TimestampView();

    private sealed class TimestampView : UserControl
    {
        private readonly Label _nowLabel;
        private readonly InputField _nowSeconds;
        private readonly InputField _nowMillis;
        private readonly InputField _tsInput;
        private readonly RichTextBox _tsOutput;
        private readonly InputField _timeInput;
        private readonly RichTextBox _timeOutput;
        private readonly Label _status;
        private readonly System.Windows.Forms.Timer _timer;

        public TimestampView()
        {
            _nowLabel = new Label
            {
                Text = "当前时间：",
                AutoSize = false,
                Height = 32,
                Width = TextRenderer.MeasureText("当前时间：2026-12-16 00:00:00 星期三", Theme.UiFont).Width + 8,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Theme.AccentTime,
                Margin = new Padding(4, 0, 0, 0),
            };
            _nowSeconds = new InputField(110, readOnly: true);
            _nowMillis = new InputField(150, readOnly: true);

            var nowBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
            };
            nowBar.Controls.AddRange(
            [
                _nowLabel,
                Ui.Caption("秒:"),
                _nowSeconds,
                Ui.Button("复制秒", () => Ui.Copy(_nowSeconds.Text), accent: Theme.AccentTime),
                Ui.Caption("毫秒:"),
                _nowMillis,
                Ui.Button("复制毫秒", () => Ui.Copy(_nowMillis.Text), accent: Theme.AccentTime),
            ]);

            _tsInput = new InputField(200, onPaste: ConvertTimestamp);
            _tsInput.PlaceholderText = "10 位秒 / 13 位毫秒";
            _tsOutput = Ui.MultilineBox(readOnly: true, allowScrollBars: false);
            var tsBar = Ui.Toolbar(
                Ui.Caption("时间戳:"),
                _tsInput,
                Ui.Button("转换", ConvertTimestamp, primary: true, accent: Theme.AccentTime));

            _timeInput = new InputField(200, onPaste: ConvertTime);
            _timeInput.Text = "2026-12-16 11:20:33";
            _timeOutput = Ui.MultilineBox(readOnly: true, allowScrollBars: false);
            var timeBar = Ui.Toolbar(
                Ui.Caption("时间:"),
                _timeInput,
                Ui.Button("转换", ConvertTime, primary: true, accent: Theme.AccentTime));

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62F));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));

            var nowPanel = Ui.Surface(nowBar, new Padding(14, 10, 14, 10));
            nowPanel.Margin = new Padding(0, 0, 0, 8);
            layout.Controls.Add(nowPanel, 0, 0);

            var tsLabel = Ui.SectionLabel("时间戳 → 时间");
            tsLabel.ForeColor = Theme.AccentTime;
            tsLabel.Margin = new Padding(2, 0, 0, 4);
            layout.Controls.Add(tsLabel, 0, 1);
            var tsPanel = Ui.Surface(BuildConverter(tsBar, _tsOutput));
            tsPanel.Margin = new Padding(0, 0, 0, 8);
            layout.Controls.Add(tsPanel, 0, 2);

            var timeLabel = Ui.SectionLabel("时间 → 时间戳");
            timeLabel.ForeColor = Theme.AccentTime;
            timeLabel.Margin = new Padding(2, 0, 0, 4);
            layout.Controls.Add(timeLabel, 0, 3);
            var timePanel = Ui.Surface(BuildConverter(timeBar, _timeOutput));
            timePanel.Margin = Padding.Empty;
            layout.Controls.Add(timePanel, 0, 4);

            _status = Ui.StatusLabel();

            Controls.Add(layout);
            Controls.Add(_status);

            _timer = new System.Windows.Forms.Timer { Interval = 1000 };
            _timer.Tick += (_, _) => UpdateNow();
            _timer.Start();
            Disposed += (_, _) => _timer.Stop();
            UpdateNow();
        }

        private static Panel BuildConverter(FlowLayoutPanel toolbar, RichTextBox output)
        {
            var panel = new Panel { Dock = DockStyle.Fill };
            panel.Controls.Add(output);
            panel.Controls.Add(toolbar);
            return panel;
        }

        private void UpdateNow()
        {
            var now = DateTimeOffset.Now;
            _nowLabel.Text = $"当前时间：{now:yyyy-MM-dd HH:mm:ss dddd}";
            _nowSeconds.Text = now.ToUnixTimeSeconds().ToString();
            _nowMillis.Text = now.ToUnixTimeMilliseconds().ToString();
        }

        private void ConvertTimestamp()
        {
            var text = _tsInput.Text.Trim();
            if (!long.TryParse(text, out var value))
            {
                SetStatus("时间戳格式不正确，请输入 10 位秒或 13 位毫秒", true);
                return;
            }
            DateTimeOffset dto;
            try
            {
                dto = text.TrimStart('-').Length <= 10
                    ? DateTimeOffset.FromUnixTimeSeconds(value)
                    : DateTimeOffset.FromUnixTimeMilliseconds(value);
            }
            catch (ArgumentOutOfRangeException)
            {
                SetStatus("时间戳超出可转换范围", true);
                return;
            }
            var local = dto.ToLocalTime();
            _tsOutput.Text = $"本地时间：{local:yyyy-MM-dd HH:mm:ss}";
            SetStatus("转换成功", false);
        }

        private void ConvertTime()
        {
            var text = _timeInput.Text.Trim();
            DateTimeOffset dto;
            if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out dto)
                && !DateTimeOffset.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out dto))
            {
                SetStatus("时间格式不正确，请输入如 2026-12-16 11:20:33", true);
                return;
            }
            _timeOutput.Text = $"秒：{dto.ToUnixTimeSeconds()}\r\n毫秒：{dto.ToUnixTimeMilliseconds()}";
            SetStatus("转换成功", false);
        }

        private void SetStatus(string text, bool isError)
        {
            _status.Text = text;
            _status.ForeColor = isError ? Theme.Error : Theme.AccentTime;
        }
    }
}
