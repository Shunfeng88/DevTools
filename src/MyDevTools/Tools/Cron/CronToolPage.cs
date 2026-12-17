using System.Runtime.InteropServices;
using System.Text;
using Cronos;

namespace MyDevTools.Tools;

public sealed class CronToolPage : IToolPage
{
    public string Title => "Cron";
    public Color Accent => Theme.AccentCron;
    public Color AccentLight => Theme.AccentCronLight;

    public Control CreateView() => new CronView();

    private sealed class CronView : UserControl
    {
        private static readonly string[] DowNames = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"];

        private static readonly Dictionary<string, int> DowNameMap = new()
        {
            ["SUN"] = 0, ["MON"] = 1, ["TUE"] = 2, ["WED"] = 3, ["THU"] = 4, ["FRI"] = 5, ["SAT"] = 6,
        };

        private static readonly Dictionary<string, int> MonthNameMap = new()
        {
            ["JAN"] = 1, ["FEB"] = 2, ["MAR"] = 3, ["APR"] = 4, ["MAY"] = 5, ["JUN"] = 6,
            ["JUL"] = 7, ["AUG"] = 8, ["SEP"] = 9, ["OCT"] = 10, ["NOV"] = 11, ["DEC"] = 12,
        };

        private readonly InputField _expr;
        private readonly NumericUpDown _count;
        private readonly CheckBox _quartzDow;
        private readonly RichTextBox _breakdown;
        private readonly RichTextBox _times;
        private readonly Label _status;

        public CronView()
        {
            _expr = new InputField(300, onPaste: ParseCurrent);
            _expr.PlaceholderText = "如 */5 * * * * 或 0 0 12 * * ?";
            _expr.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                ParseCurrent();
            };

            _count = new NumericUpDown { Minimum = 1, Maximum = 50, Value = 10, Width = 56, Font = Theme.UiFont, Margin = new Padding(0, 3, 6, 0) };
            _quartzDow = new CheckBox
            {
                Text = "周编号 1=周日(ppet)",
                AutoSize = false,
                Width = TextRenderer.MeasureText("周编号 1=周日(ppet)", Theme.UiFont).Width + 24,
                Height = 32,
                Checked = true,
                ForeColor = Theme.Text,
                Margin = new Padding(2, 0, 0, 0),
            };
            _breakdown = new RichTextBox
            {
                Dock = DockStyle.Fill,
                Font = Theme.MonoFont,
                BorderStyle = BorderStyle.None,
                ReadOnly = true,
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                ScrollBars = RichTextBoxScrollBars.None,
                DetectUrls = false,
                WordWrap = false,
                Margin = Padding.Empty,
            };
            _times = new RichTextBox
            {
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 12F),
                BorderStyle = BorderStyle.None,
                ReadOnly = true,
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                ScrollBars = RichTextBoxScrollBars.None,
                DetectUrls = false,
                WordWrap = false,
                Margin = Padding.Empty,
            };
            _status = Ui.StatusLabel();

            var expressionBar = Ui.Toolbar(
                Ui.Caption("表达式:"),
                _expr,
                Ui.Button("解析", ParseCurrent, primary: true, accent: Theme.AccentCron),
                Ui.Caption("次数:"),
                _count,
                _quartzDow);

            var presetBar = Ui.Toolbar(
                Ui.Caption("预设:"),
                Ui.Button("每小时整点", () => ApplyPreset("0 0 * * * ?"), accent: Theme.AccentCron),
                Ui.Button("每天零点", () => ApplyPreset("0 0 0 * * ?"), accent: Theme.AccentCron),
                Ui.Button("每天中午12点", () => ApplyPreset("0 0 12 * * ?"), accent: Theme.AccentCron),
                Ui.Button("每月1号零点", () => ApplyPreset("0 0 0 1 * ?"), accent: Theme.AccentCron),
                Ui.Button("每周一零点", () => ApplyPreset("0 0 0 ? * MON"), accent: Theme.AccentCron));
            expressionBar.Padding = new Padding(0, 0, 0, 4);
            presetBar.Padding = new Padding(0, 0, 0, 4);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 46F));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 54F));

            var breakdownLabel = Ui.SectionLabel("字段拆解");
            breakdownLabel.ForeColor = Theme.AccentCron;
            breakdownLabel.Margin = new Padding(2, 0, 0, 0);
            var breakdownPanel = Ui.Surface(_breakdown, new Padding(14, 2, 14, 4));
            breakdownPanel.Margin = new Padding(0, 0, 0, 2);
            var timesLabel = Ui.SectionLabel("最近执行时间（本地时区）");
            timesLabel.ForeColor = Theme.AccentCron;
            timesLabel.Margin = new Padding(2, 0, 0, 0);
            var timesPanel = Ui.Surface(_times, new Padding(14, 2, 14, 4));
            timesPanel.Margin = Padding.Empty;
            layout.Controls.Add(breakdownLabel, 0, 0);
            layout.Controls.Add(breakdownPanel, 0, 1);
            layout.Controls.Add(timesLabel, 0, 2);
            layout.Controls.Add(timesPanel, 0, 3);

            Controls.Add(layout);
            Controls.Add(presetBar);
            Controls.Add(expressionBar);
            Controls.Add(_status);
        }

        private void ApplyPreset(string expression)
        {
            _expr.Text = expression;
            ParseCurrent();
        }

        private void ParseCurrent()
        {
            var raw = _expr.Text.Trim();
            if (raw.Length == 0)
            {
                SetStatus("请输入 Cron 表达式", true);
                return;
            }

            _breakdown.Clear();
            _times.Clear();

            try
            {
                if (raw.StartsWith('@'))
                {
                    var macroExpression = CronExpression.Parse(raw);
                    var macroSummary = DescribeMacro(raw);
                    var macroSegments = new List<(string Text, Color Color)> { ($"宏表达式：{raw}\r\n", Theme.SubText) };
                    if (macroSummary.Length > 0)
                    {
                        macroSegments.Add(($"执行周期：{macroSummary}", Theme.AccentCron));
                    }
                    SetBreakdown(macroSegments);
                    ShowOccurrences(macroExpression, null);
                    SetStatus("解析成功（宏表达式）", false);
                    return;
                }

                var tokens = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length is not (5 or 6 or 7))
                {
                    SetStatus("表达式应为 5 段（分 时 日 月 周）、6 段（秒 分 时 日 月 周）或 7 段（再加年）", true);
                    return;
                }

                // 容错："/n" 视为 "*/n"
                tokens = tokens.Select(t => t.StartsWith('/') ? "*" + t : t).ToArray();
                var parseTokens = (string[])tokens.Clone();
                var dowIndex = tokens.Length == 5 ? 4 : 5;
                if (_quartzDow.Checked)
                {
                    parseTokens[dowIndex] = ConvertQuartzDow(parseTokens[dowIndex]);
                }

                var rows = new List<(string Label, string Token, string Desc)>();
                CronExpression cron;
                Func<int, bool>? yearFilter = null;

                if (tokens.Length == 5)
                {
                    cron = CronExpression.Parse(string.Join(" ", parseTokens), CronFormat.Standard);
                    AppendBreakdownRow(rows, "分", parseTokens[0], CronField.Minute);
                    AppendBreakdownRow(rows, "时", parseTokens[1], CronField.Hour);
                    AppendBreakdownRow(rows, "日", parseTokens[2], CronField.DayOfMonth);
                    AppendBreakdownRow(rows, "月", parseTokens[3], CronField.Month);
                    AppendBreakdownRow(rows, "周", parseTokens[4], CronField.DayOfWeek);
                }
                else
                {
                    var cronText = tokens.Length == 7 ? string.Join(" ", parseTokens[..6]) : string.Join(" ", parseTokens);
                    cron = CronExpression.Parse(cronText, CronFormat.IncludeSeconds);
                    AppendBreakdownRow(rows, "秒", parseTokens[0], CronField.Second);
                    AppendBreakdownRow(rows, "分", parseTokens[1], CronField.Minute);
                    AppendBreakdownRow(rows, "时", parseTokens[2], CronField.Hour);
                    AppendBreakdownRow(rows, "日", parseTokens[3], CronField.DayOfMonth);
                    AppendBreakdownRow(rows, "月", parseTokens[4], CronField.Month);
                    AppendBreakdownRow(rows, "周", parseTokens[5], CronField.DayOfWeek);
                    if (tokens.Length == 7)
                    {
                        yearFilter = ParseYearField(tokens[6]);
                        AppendBreakdownRow(rows, "年", tokens[6], CronField.Year);
                    }
                }

                var yearFieldRaw = tokens.Length == 7 ? tokens[6] : null;
                var summary = Summarize(parseTokens, tokens.Length, yearFieldRaw);
                var segments = new List<(string Text, Color Color)>
                {
                    ($"执行周期：{summary}\r\n", Theme.AccentCron),
                };
                foreach (var row in rows)
                {
                    segments.Add(($"{row.Label}  ", Theme.SubText));
                    segments.Add((row.Token.PadRight(14), Theme.JsonKey));
                    segments.Add((row.Desc + "\r\n", Theme.Text));
                }
                SetBreakdown(segments);
                ShowOccurrences(cron, yearFilter);
                SetStatus("解析成功", false);
            }
            catch (FormatException ex)
            {
                SetStatus($"解析失败：{Flatten(ex.Message)}", true);
            }
        }

        private static string Flatten(string message) => message.Replace("\r", " ").Replace("\n", " ");

        private void ShowOccurrences(CronExpression cron, Func<int, bool>? yearFilter)
        {
            var count = (int)_count.Value;
            var zone = TimeZoneInfo.Local;
            DateTimeOffset? from = DateTimeOffset.Now;
            var attempts = 0;
            var found = 0;
            var sb = new StringBuilder();
            while (found < count && attempts < 50000)
            {
                var next = cron.GetNextOccurrence(from.Value, zone);
                if (!next.HasValue) break;
                from = next;
                attempts++;
                if (yearFilter != null && !yearFilter(next.Value.Year)) continue;
                found++;
                sb.Append(next.Value.ToString("yyyy-MM-dd HH:mm:ss")).AppendLine();
            }
            SetTimesText(found > 0 ? sb.ToString() : "在可搜索范围内没有匹配的执行时间");
        }

        private void SetTimesText(string text)
        {
            _times.Text = text;
            SetLineSpacing(_times, 4, 330);
        }

        private static void SetLineSpacing(RichTextBox box, byte rule, int twips)
        {
            if (!box.IsHandleCreated) return;
            var format = new ParaFormat2
            {
                cbSize = (uint)Marshal.SizeOf<ParaFormat2>(),
                dwMask = PfmLineSpacing,
                bLineSpacingRule = rule,
                dyLineSpacing = twips,
                rgxTabs = new int[32],
            };
            var ptr = Marshal.AllocHGlobal((int)format.cbSize);
            try
            {
                Marshal.StructureToPtr(format, ptr, false);
                box.SelectAll();
                SendMessage(box.Handle, EmSetParaFormat, IntPtr.Zero, ptr);
                box.Select(0, 0);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        private const int EmSetParaFormat = 0x447;
        private const uint PfmLineSpacing = 0x100;

        [StructLayout(LayoutKind.Sequential)]
        private struct ParaFormat2
        {
            public uint cbSize;
            public uint dwMask;
            public short wNumbering;
            public short wEffects;
            public int dxStartIndent;
            public int dxRightIndent;
            public int dxOffset;
            public short wAlignment;
            public short cTabCount;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public int[] rgxTabs;
            public int dySpaceBefore;
            public int dySpaceAfter;
            public int dyLineSpacing;
            public short sStyle;
            public byte bLineSpacingRule;
            public byte bOutlineLevel;
            public short wShadingWeight;
            public short wShadingStyle;
            public short wNumberingStart;
            public short wNumberingStyle;
            public short wNumberingTab;
            public short wBorderSpace;
            public short wBorderWidth;
            public short wBorders;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private void SetStatus(string text, bool isError)
        {
            _status.Text = text;
            _status.ForeColor = isError ? Theme.Error : Theme.AccentCron;
        }

        private enum CronField { Second, Minute, Hour, DayOfMonth, Month, DayOfWeek, Year }

        private static void AppendBreakdownRow(List<(string Label, string Token, string Desc)> rows, string label, string token, CronField kind)
        {
            rows.Add((label, token, DescribeField(kind, token)));
        }

        private void SetBreakdown(IEnumerable<(string Text, Color Color)> segments)
        {
            _breakdown.ReadOnly = false;
            _breakdown.Clear();
            foreach (var (text, color) in segments)
            {
                _breakdown.SelectionStart = _breakdown.TextLength;
                _breakdown.SelectionLength = 0;
                _breakdown.SelectionColor = color;
                _breakdown.AppendText(text);
            }
            _breakdown.SelectionStart = 0;
            _breakdown.SelectionLength = 0;
            _breakdown.SelectionColor = Theme.Text;
            _breakdown.ReadOnly = true;
        }

        private static string DescribeField(CronField field, string token)
        {
            var t = token.Trim();
            if (t is "*" or "?")
            {
                return field switch
                {
                    CronField.Second => "每秒",
                    CronField.Minute => "每分钟",
                    CronField.Hour => "每小时",
                    CronField.DayOfMonth => "每天",
                    CronField.Month => "每月",
                    CronField.DayOfWeek => "任意星期",
                    _ => "每年",
                };
            }
            var parts = t.Split(',').Select(item => DescribeItem(field, item.Trim())).Where(s => s.Length > 0);
            return string.Join("、", parts);
        }

        private static string DescribeItem(CronField field, string item)
        {
            var unit = UnitOf(field);
            var slash = item.IndexOf('/');
            if (slash >= 0)
            {
                var head = item[..slash];
                var step = item[(slash + 1)..];
                if (head is "*" or "?")
                {
                    return field switch
                    {
                        CronField.DayOfMonth => $"每 {step} 天",
                        CronField.Month => $"每 {step} 个月",
                        CronField.DayOfWeek => $"每 {step} 个单位",
                        _ => $"每 {step} {unit}",
                    };
                }
                if (head.Contains('-'))
                {
                    var bounds = head.Split('-', 2);
                    return $"{FormatValue(field, bounds[0])} 到 {FormatValue(field, bounds[1])} 每 {step} {unit}";
                }
                return $"从 {FormatValue(field, head)} 开始每 {step} {unit}";
            }
            if (item.Contains('#'))
            {
                var seg = item.Split('#', 2);
                return $"每月第 {seg[1]} 个{FormatValue(field, seg[0])}";
            }
            if (item.EndsWith("LW", StringComparison.OrdinalIgnoreCase)) return "本月最后一个工作日";
            if (item == "L") return field == CronField.DayOfMonth ? "本月最后一天" : "最后一个";
            if (item.EndsWith('W') && item.Length > 1) return $"离 {FormatValue(field, item[..^1])} 最近的工作日";
            if (item.EndsWith('L') && item.Length > 1) return $"最后一个{FormatValue(field, item[..^1])}";
            if (item.Contains('-'))
            {
                var bounds = item.Split('-', 2);
                return $"{FormatValue(field, bounds[0])} 到 {FormatValue(field, bounds[1])}";
            }
            return FormatValue(field, item);
        }

        private static string UnitOf(CronField field) => field switch
        {
            CronField.Second => "秒",
            CronField.Minute => "分钟",
            CronField.Hour => "小时",
            CronField.DayOfMonth => "天",
            CronField.Month => "个月",
            CronField.DayOfWeek => "个",
            _ => "年",
        };

        private static string FormatValue(CronField field, string value)
        {
            var v = value.Trim();
            if (field == CronField.Month && MonthNameMap.TryGetValue(v.ToUpperInvariant(), out var monthNumber))
            {
                return $"{monthNumber} 月";
            }
            if (field == CronField.DayOfWeek && DowNameMap.TryGetValue(v.ToUpperInvariant(), out var namedDow))
            {
                return DowNames[namedDow];
            }
            switch (field)
            {
                case CronField.Second: return $"第 {v} 秒";
                case CronField.Minute: return $"第 {v} 分";
                case CronField.Hour: return $"{v} 时";
                case CronField.DayOfMonth: return $"{v} 号";
                case CronField.Month: return $"{v} 月";
                case CronField.DayOfWeek:
                    if (int.TryParse(v, out var dow) && NormalizeDow(dow) >= 0) return DowNames[NormalizeDow(dow)];
                    return v;
                default: return $"{v} 年";
            }
        }

        private static int NormalizeDow(int dow) => dow switch
        {
            7 => 0,
            >= 0 and <= 6 => dow,
            _ => -1,
        };

        private static bool IsWildcard(string token) => token is "*" or "?" or "*/1";

        private static bool IsSingleValue(string token) => int.TryParse(token, out _);

        private static string DescribeMacro(string raw) => raw.ToLowerInvariant() switch
        {
            "@every_second" => "每秒执行一次",
            "@every_minute" => "每分钟执行一次",
            "@hourly" => "每小时整点执行一次",
            "@daily" or "@midnight" => "每天 00:00 执行一次",
            "@weekly" => "每周日 00:00 执行一次",
            "@monthly" => "每月 1 号 00:00 执行一次",
            "@yearly" or "@annually" => "每年 1 月 1 号 00:00 执行一次",
            _ => "",
        };

        private static string Summarize(string[] tokens, int fieldCount, string? yearField)
        {
            var sec = fieldCount == 5 ? "" : tokens[0];
            var min = fieldCount == 5 ? tokens[0] : tokens[1];
            var hour = fieldCount == 5 ? tokens[1] : tokens[2];
            var dom = fieldCount == 5 ? tokens[2] : tokens[3];
            var month = fieldCount == 5 ? tokens[3] : tokens[4];
            var dow = fieldCount == 5 ? tokens[4] : tokens[5];

            var prefix = new StringBuilder();
            if (yearField != null && !IsWildcard(yearField))
            {
                prefix.Append(DescribeField(CronField.Year, yearField)).Append("，");
            }
            if (!IsWildcard(month))
            {
                prefix.Append(DescribeField(CronField.Month, month)).Append("，");
            }
            var domRestricted = !IsWildcard(dom);
            var dowRestricted = !IsWildcard(dow);
            if (domRestricted && dowRestricted)
            {
                prefix.Append("每月 ").Append(DescribeField(CronField.DayOfMonth, dom))
                    .Append("且").Append(DescribeField(CronField.DayOfWeek, dow)).Append("，");
            }
            else if (domRestricted)
            {
                var desc = DescribeField(CronField.DayOfMonth, dom);
                prefix.Append(desc.StartsWith('每') || desc.StartsWith('本') ? desc : $"每月 {desc}").Append("，");
            }
            else if (dowRestricted)
            {
                var desc = DescribeField(CronField.DayOfWeek, dow);
                prefix.Append(desc.StartsWith('每') || desc.StartsWith('最') ? desc : $"每{desc}").Append("，");
            }

            var hasSec = fieldCount != 5;
            var secWild = !hasSec || IsWildcard(sec);
            var minWild = IsWildcard(min);
            var hourWild = IsWildcard(hour);
            var dateRestricted = prefix.Length > 0;
            string time;

            if (hourWild && minWild && secWild)
            {
                time = hasSec ? "每秒" : "每分钟";
            }
            else if (hourWild && minWild)
            {
                time = IsSingleValue(sec) ? $"每分钟的第 {sec} 秒" : DescribeField(CronField.Second, sec);
            }
            else if (hourWild)
            {
                if (IsSingleValue(min))
                {
                    time = $"每小时第 {min} 分";
                    if (!secWild)
                    {
                        time += IsSingleValue(sec) ? $"第 {sec} 秒" : $"的{DescribeField(CronField.Second, sec)}";
                    }
                }
                else
                {
                    time = DescribeField(CronField.Minute, min);
                    if (!secWild)
                    {
                        time += IsSingleValue(sec) ? $"的第 {sec} 秒" : $"的{DescribeField(CronField.Second, sec)}";
                    }
                }
            }
            else if (IsSingleValue(hour) && IsSingleValue(min))
            {
                var clockWithSec = hasSec && IsSingleValue(sec);
                var clock = clockWithSec
                    ? $"{hour.PadLeft(2, '0')}:{min.PadLeft(2, '0')}:{sec.PadLeft(2, '0')}"
                    : $"{hour.PadLeft(2, '0')}:{min.PadLeft(2, '0')}";
                time = dateRestricted ? clock : $"每天 {clock}";
                if (!secWild && !clockWithSec)
                {
                    time += IsSingleValue(sec) ? $" 的第 {sec} 秒" : $" 的{DescribeField(CronField.Second, sec)}";
                }
            }
            else if (IsSingleValue(hour))
            {
                time = $"每天 {hour} 时";
                time += IsSingleValue(min) ? $"第 {min} 分" : DescribeField(CronField.Minute, min);
                if (!secWild)
                {
                    time += IsSingleValue(sec) ? $"第 {sec} 秒" : $"的{DescribeField(CronField.Second, sec)}";
                }
            }
            else
            {
                time = DescribeField(CronField.Hour, hour);
                if (IsSingleValue(min))
                {
                    time += $"的第 {min} 分";
                    if (!secWild)
                    {
                        time += IsSingleValue(sec) ? $"第 {sec} 秒" : $"的{DescribeField(CronField.Second, sec)}";
                    }
                }
                else if (!minWild)
                {
                    time += $"内{DescribeField(CronField.Minute, min)}";
                }
                if (minWild && !secWild)
                {
                    time += $"内{DescribeField(CronField.Second, sec)}";
                }
            }

            return prefix + time + "执行一次";
        }

        // ppet/Quartz 周编号 1=周日..7=周六 → Cronos 0=周日..6=周六
        private static string ConvertQuartzDow(string dowField)
        {
            return string.Join(",", dowField.Split(',').Select(ConvertQuartzDowItem));
        }

        private static string ConvertQuartzDowItem(string rawItem)
        {
            var item = rawItem.Trim();
            var stepSuffix = "";
            var slash = item.IndexOf('/');
            if (slash >= 0)
            {
                stepSuffix = item[slash..];
                item = item[..slash];
            }
            var tail = "";
            var hash = item.IndexOf('#');
            if (hash >= 0)
            {
                tail = item[hash..];
                item = item[..hash];
            }
            else if (item.Length > 1 && item.EndsWith('L'))
            {
                tail = "L";
                item = item[..^1];
            }
            if (item is "*" or "?" or "H")
            {
                return rawItem.Trim();
            }
            var range = item.Split('-', 2);
            var converted = string.Join("-", range.Select(ConvertQuartzDowValue));
            return converted + tail + stepSuffix;
        }

        private static string ConvertQuartzDowValue(string value)
        {
            if (!int.TryParse(value, out var number)) return value;
            if (number is < 1 or > 7)
            {
                throw new FormatException($"周字段数字须在 1~7 之间（1=周日）: {value}");
            }
            return (number - 1).ToString();
        }

        private static Func<int, bool>? ParseYearField(string field)
        {
            var t = field.Trim();
            if (t is "*" or "?") return null;
            var rules = t.Split(',').Select(ParseYearItem).ToArray();
            return year => rules.Any(rule => year >= rule.Lo && year <= rule.Hi && (year - rule.Lo) % rule.Step == 0);
        }

        private static (int Lo, int Hi, int Step) ParseYearItem(string rawItem)
        {
            var item = rawItem.Trim();
            var hasSlash = false;
            var step = 1;
            var slash = item.IndexOf('/');
            if (slash >= 0)
            {
                hasSlash = true;
                if (!int.TryParse(item[(slash + 1)..], out step) || step <= 0)
                {
                    throw new FormatException($"年字段步长无效：{rawItem}");
                }
                item = item[..slash];
            }
            if (item is "*" or "?")
            {
                return (1970, 9999, step);
            }
            if (item.Contains('-'))
            {
                var bounds = item.Split('-', 2);
                if (!int.TryParse(bounds[0], out var lo) || !int.TryParse(bounds[1], out var hi) || lo > hi)
                {
                    throw new FormatException($"年字段范围无效：{rawItem}");
                }
                return (lo, hi, step);
            }
            if (!int.TryParse(item, out var single))
            {
                throw new FormatException($"年字段无效：{rawItem}");
            }
            return hasSlash ? (single, 9999, step) : (single, single, 1);
        }
    }
}
