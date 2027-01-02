using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ReportGenerator.Runner
{
    internal sealed class Choice { public string Value = "", Text = ""; public override string ToString() => Text; }

    /// <summary>חודש ושנה בשתי רשימות, כמו באתר. הערך הוא yyyy-MM, או ריק.</summary>
    internal sealed class MonthBox : Panel
    {
        private readonly ComboBox _month = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 125, Dock = DockStyle.Right }, _year = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 85, Dock = DockStyle.Left };
        public MonthBox()
        {
            Height = _month.PreferredHeight; var names = CultureInfo.GetCultureInfo("he-IL").DateTimeFormat; var now = DateTime.Today.Year;
            _month.Items.Add(new Choice()); for (var i = 1; i <= 12; i++) _month.Items.Add(new Choice { Value = i.ToString("00"), Text = $"{i:00} {new DateTime(2000, i, 1).ToString("MMMM", names)}" });
            _year.Items.Add(new Choice()); for (var y = now + 2; y > now - 31; y--) _year.Items.Add(new Choice { Value = y.ToString("0000"), Text = y.ToString("0000") });
            _month.SelectedIndexChanged += (s, e) => { if (_month.SelectedIndex > 0 && _year.SelectedIndex <= 0) Pick(_year, now.ToString("0000")); else if (_month.SelectedIndex <= 0) _year.SelectedIndex = 0; };
            _month.AccessibleName = "חודש"; _year.AccessibleName = "שנה"; Controls.Add(_month); Controls.Add(_year);
        }
        private static string Of(ComboBox box) => (box.SelectedItem as Choice)?.Value ?? "";
        private static void Pick(ComboBox box, string value)
        {
            var at = box.Items.Cast<Choice>().ToList().FindIndex(c => c.Value == value);
            if (at < 0) { box.Items.Add(new Choice { Value = value, Text = value }); at = box.Items.Count - 1; }
            box.SelectedIndex = at;
        }
        public string Value
        {
            get => Of(_month).Length > 0 && Of(_year).Length > 0 ? $"{Of(_year)}-{Of(_month)}" : "";
            set { var ok = value.Length >= 7 && DateTime.TryParseExact(value.Substring(0, 7), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out _); Pick(_year, ok ? value.Substring(0, 4) : ""); Pick(_month, ok ? value.Substring(5, 2) : ""); }
        }
    }

    /// <summary>פרמטר אחד: התווית, והשדה שמתאים לסוג שלו. הערך עובר כטקסט, כמו ב-API.</summary>
    internal sealed class ParameterBox
    {
        private readonly Control _input; private readonly bool _multiple; private readonly string _kind;
        public string Name { get; } public string Default { get; } public bool Required { get; } public string Label { get; }
        public Control Input => _input;

        public ParameterBox(Dictionary<string, object?> p, IReadOnlyList<Choice>? choices)
        {
            Name = Json.Text(p, "name"); Default = Json.Text(p, "value"); Required = Json.Flag(p, "required"); _kind = Json.Text(p, "kind"); _multiple = Json.Flag(p, "multiple");
            Label = Json.Text(p, "label") is { Length: > 0 } label ? label : Name;
            if (_multiple && choices != null) { var list = new CheckedListBox { CheckOnClick = true, Height = 92, IntegralHeight = false }; list.Items.AddRange(choices.ToArray<object>()); _input = list; }
            else if (choices != null || _kind == "boolean" && !_multiple)
            {
                var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }; box.Items.Add(new Choice());
                box.Items.AddRange((choices ?? new[] { new Choice { Value = "true", Text = "כן" }, new Choice { Value = "false", Text = "לא" } }).ToArray<object>()); _input = box;
            }
            else if (!_multiple && _kind == "month") _input = new MonthBox();
            else if (!_multiple && _kind == "date") _input = new DateTimePicker { ShowCheckBox = true, Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy", RightToLeft = RightToLeft.No };
            else _input = new TextBox();
            _input.Width = 220; _input.AccessibleName = Label; Value = Default;
        }

        public string Value
        {
            get
            {
                switch (_input)
                {
                    case CheckedListBox list: return Many(list.CheckedItems.Cast<Choice>().Select(c => c.Value));
                    case ComboBox box: return (box.SelectedItem as Choice)?.Value ?? "";
                    case MonthBox month: return month.Value;
                    case DateTimePicker date: return date.Checked ? date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
                    default: return _multiple ? Many(_input.Text.Split(',').Select(t => t.Trim()).Where(t => t.Length > 0)) : _input.Text.Trim();
                }
            }
            set
            {
                var many = new List<string>(); if (_multiple && value.Length > 0) try { many = Json.List(Json.Parse(value)).Select(v => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "").ToList(); } catch (ArgumentException) { many.Add(value); }
                switch (_input)
                {
                    case CheckedListBox list: for (var i = 0; i < list.Items.Count; i++) list.SetItemChecked(i, many.Contains(((Choice)list.Items[i]).Value)); break;
                    case ComboBox box: box.SelectedIndex = Math.Max(0, box.Items.Cast<Choice>().ToList().FindIndex(c => c.Value == value)); break;
                    case MonthBox month: month.Value = value; break;
                    case DateTimePicker date:
                        if (DateTime.TryParseExact(value.Length > 10 ? value.Substring(0, 10) : value, new[] { "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) { date.Value = d; date.Checked = true; }
                        else { date.Value = DateTime.Today; date.Checked = false; }
                        break;
                    default: _input.Text = _multiple ? string.Join(", ", many) : value; break;
                }
            }
        }
        private static string Many(IEnumerable<string> values) { var list = values.ToArray(); return list.Length == 0 ? "" : Json.Write(list); }
    }
}
