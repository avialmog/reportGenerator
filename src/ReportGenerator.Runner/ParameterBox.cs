using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ReportGenerator.Runner
{
    internal sealed class Choice { public string Value = "", Text = ""; public override string ToString() => Text; }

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
            else if (!_multiple && _kind is "date" or "month") _input = new DateTimePicker { ShowCheckBox = true, Format = DateTimePickerFormat.Custom, CustomFormat = _kind == "month" ? "MM/yyyy" : "dd/MM/yyyy", RightToLeft = RightToLeft.No };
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
                    case DateTimePicker date: return date.Checked ? date.Value.ToString(_kind == "month" ? "yyyy-MM" : "yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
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
                    case DateTimePicker date:
                        if (DateTime.TryParseExact(value.Length > 10 ? value.Substring(0, 10) : value, new[] { "yyyy-MM-dd", "yyyy-MM" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) { date.Value = d; date.Checked = true; }
                        else { date.Value = _kind == "month" ? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1) : DateTime.Today; date.Checked = false; }
                        break;
                    default: _input.Text = _multiple ? string.Join(", ", many) : value; break;
                }
            }
        }
        private static string Many(IEnumerable<string> values) { var list = values.ToArray(); return list.Length == 0 ? "" : Json.Write(list); }
    }
}
