// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FluentCode.Services.NativeUi;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;
using WinUI.TableView;

namespace FluentCode.Pages.OpenCode;

internal sealed partial class NativeUiRenderer
{
    private sealed class TableRow
    {
        internal TableRow(int index, int columns)
        {
            Index = index; Values = new object?[columns]; Owners = new TableViewCell?[columns];
            Slots = Enumerable.Range(0, columns).Select(_ => new TableSlot()).ToArray();
            Cells = Slots.Select(slot => new Border { VerticalAlignment = VerticalAlignment.Center, Child = slot }).ToArray();
        }
        internal int Index { get; }
        internal object?[] Values { get; }
        // A cell is a Border (padding) around a slot that holds the content.
        internal TableSlot[] Slots { get; }
        internal Border[] Cells { get; }
        internal TableViewCell?[] Owners { get; }
    }
    /// <summary>
    /// Holds one cell's content. Content that cannot wrap (a badge, a button) is measured with
    /// <see cref="NativeUiTableLayout.RoundingSlack"/> more room than the cell has and laid out at the width it asked
    /// for; the reason is at that constant. Anything else is measured and laid out in the cell's own width.
    /// </summary>
    private sealed partial class TableSlot : Panel
    {
        internal bool Loose;
        protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size available)
        {
            if (Children.Count == 0) return new(0, 0);
            var child = Children[0];
            child.Measure(Loose ? new(available.Width + NativeUiTableLayout.RoundingSlack, available.Height) : available);
            return new(Math.Min(child.DesiredSize.Width, available.Width), Math.Min(child.DesiredSize.Height, available.Height));
        }
        protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size final)
        {
            if (Children.Count > 0) Children[0].Arrange(new(0, 0, Loose ? Math.Max(final.Width, Children[0].DesiredSize.Width) : final.Width, final.Height));
            return final;
        }
    }
    /// <summary>
    /// Holds the table and plans its column widths from the width the parent offers, in the measure pass, when that
    /// width or the table's data has changed. The offer does not depend on the table's columns, so no plan can bring
    /// about the width that asks for another plan. Planned from the table's own width, a table in a parent that sizes
    /// to its content (a Row, a Box laid out as a row, a Col with an alignment) went back and forth between two plans
    /// until XAML gave up: with text columns of 63 and 482 DIP it was 161 DIP wide while both shared, 148 with the
    /// first as wide as its content, and 161 again.
    /// The control turns the plan into pixels in its own size-changed handler, from its arranged width
    /// (src/TableViewHeaderRow.cs:281-357); that cannot change what the parent offers.
    /// </summary>
    private sealed partial class TableHost : Panel
    {
        private double _offer; private bool _planned;
        /// <summary>Sets the columns for an offered width.</summary>
        internal Action<double>? Plan;
        /// <summary>How often the columns were planned; the card probe reads it.</summary>
        internal int Plans { get; private set; }
        /// <summary>The data changed: the next measure pass plans again, for what is offered then.</summary>
        internal void Replan() { _planned = false; InvalidateMeasure(); }
        protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size available)
        {
            if (Children.Count == 0) return new(0, 0);
            if (!_planned || available.Width != _offer) { _offer = available.Width; _planned = true; Plans++; Plan?.Invoke(_offer); }
            Children[0].Measure(available);
            // Never wider than the offer: a table whose columns need more scrolls sideways inside itself.
            return new(Math.Min(Children[0].DesiredSize.Width, available.Width), Children[0].DesiredSize.Height);
        }
        protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size final)
        {
            if (Children.Count > 0) Children[0].Arrange(new(0, 0, final.Width, final.Height));
            // The control scrolls its rows inside itself, but lays its header out at the full width of the columns
            // and cuts it only on the left (src/TableViewHeaderRow.cs:110-131). Nothing of a table is drawn past this box.
            if (Clip is not RectangleGeometry clip || clip.Rect.Width != final.Width || clip.Rect.Height != final.Height)
                Clip = new RectangleGeometry { Rect = new(0, 0, final.Width, final.Height) };
            return final;
        }
    }
    private sealed partial class ComponentColumn(int index) : TableViewColumn
    {
        public override FrameworkElement GenerateElement(TableViewCell cell, object? dataItem)
        {
            if (dataItem is not TableRow row) return new TextBlock { Text = NativeUiValues.Text(dataItem) };
            var content = row.Cells[index]; var previous = row.Owners[index];
            if (!ReferenceEquals(previous, cell))
            {
                // Parent is the template's ContentPresenter, not the logical cell.
                // Clear the previous Content owner before a recycled cell claims it.
                if (previous is not null && ReferenceEquals(previous.Content, content)) previous.Content = null;
                Detach(content); row.Owners[index] = cell;
            }
            return content;
        }
        public override FrameworkElement GenerateEditingElement(TableViewCell cell, object? dataItem) => GenerateElement(cell, dataItem);
        // TableView initially creates cells before the row Content is assigned, then refreshes them.
        public override void RefreshElement(TableViewCell cell, object? dataItem)
        {
            var content = GenerateElement(cell, dataItem);
            if (!ReferenceEquals(cell.Content, content)) cell.Content = content;
        }
        public override object? GetCellContent(object? dataItem) => dataItem is TableRow row ? row.Values[index] is NativeUiElement element ? S(element, "text") : row.Values[index] : null;
        public override object? GetClipboardContent(object? dataItem) => NativeUiValues.Text(GetCellContent(dataItem));
    }
    private SKColor ChartColor(int index)
    {
        var color = NativeUiTheme.ChartColor(index, _root.ActualTheme);
        return new SKColor(color.R, color.G, color.B, color.A);
    }
    private static string FormatChart(double value, NativeUiElement node)
    {
        if (!double.IsFinite(value)) return "—";
        var number = value.ToString("N2", CultureInfo.GetCultureInfo("en-US")).TrimEnd('0').TrimEnd('.');
        if (S(node, "format") == "percent") return number + "%";
        if (S(node, "format") != "currency") return number;
        var code = S(node, "currency").ToUpperInvariant();
        var symbol = code switch { "EUR" => "€", "GBP" => "£", "CNY" or "JPY" => "¥", "USD" or "" => "$", _ => code + " " };
        return symbol + number;
    }
    private Visual? CreateData(string type, string key, int depth)
    {
        if (type == "Table")
        {
            var table = new TableView { AutoGenerateColumns = false, IsReadOnly = true, CanResizeColumns = true, CanSortColumns = true, CanFilterColumns = false, MinHeight = 80, HorizontalAlignment = HorizontalAlignment.Stretch };
            var tableHost = new TableHost { Children = { table } };
            var visual = new Visual(tableHost); string signature = ""; TableRow[] currentRows = [];
            // Widths follow NativeUiTableLayout. `assigned` is what this code last set on each column: a column whose
            // width is something else was resized by the user (a drag sets pixels, a double-click on the sizer sets
            // Auto) and is left alone from then on.
            NativeUiTableLayout.Spec[] specs = []; GridLength[] assigned = [];
            void PlanWidths(double offer)
            {
                if (visual.Disposed || table.Columns.Count != specs.Length) return;
                var available = NativeUiTableLayout.Available(offer);
                var input = new NativeUiTableLayout.Spec[specs.Length];
                for (var c = 0; c < specs.Length; c++)
                {
                    var column = table.Columns[c];
                    input[c] = column.Width.Equals(assigned[c]) ? specs[c] : specs[c] with { Taken = column.Width.IsAbsolute ? column.Width.Value : column.ActualWidth };
                }
                var plan = NativeUiTableLayout.Plan(input, available);
                for (var c = 0; c < plan.Length; c++)
                {
                    if (!plan[c].Planned) continue;
                    var column = table.Columns[c]; var width = plan[c].Auto ? GridLength.Auto : new GridLength(plan[c].Star, GridUnitType.Star);
                    double? min = plan[c].Auto ? null : plan[c].Min;
                    double? max = plan[c].Max > 0 ? plan[c].Max : null;
                    if (column.MinWidth != min) column.MinWidth = min;
                    if (column.MaxWidth != max) column.MaxWidth = max;
                    assigned[c] = width;
                    if (!column.Width.Equals(width)) column.Width = width;
                }
                // No column shares: the table is as wide as its columns and sits at the start. Otherwise it fills.
                var alignment = NativeUiTableLayout.Hugs(plan) ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
                if (table.HorizontalAlignment != alignment) table.HorizontalAlignment = alignment;
            }
            // Planned by the host, from the width it is offered: see TableHost.
            tableHost.Plan = PlanWidths;
            visual.Apply = node =>
            {
                NativeUiTheme.Table(table, _root.ActualTheme);
                var columns = (P(node, "columns") as IReadOnlyList<object?> ?? []).Select(NativeUiValues.Text).ToArray();
                var rows = (P(node, "rows") as IReadOnlyList<object?> ?? []).OfType<IReadOnlyList<object?>>().ToArray();
                table.MaxHeight = NativeUiTableLayout.MaxHeight(rows.Length);
                // The columns are rebuilt only when their names change, so widths the user set and the sort order
                // survive a re-render, also one that adds or removes rows.
                var nextSignature = string.Join("\0", columns); var rebuilt = signature != nextSignature;
                if (rebuilt)
                {
                    table.Columns.Clear(); assigned = new GridLength[columns.Length];
                    for (var c = 0; c < columns.Length; c++)
                    {
                        assigned[c] = GridLength.Auto;
                        table.Columns.Add(new ComponentColumn(c) { Header = columns[c], Width = assigned[c], CanSort = true, CanFilter = false, IsReadOnly = true });
                    }
                    currentRows = []; signature = nextSignature;
                }
                if (currentRows.Length != rows.Length) currentRows = rows.Select((_, i) => new TableRow(i, columns.Length)).ToArray();
                var earlier = specs; specs = new NativeUiTableLayout.Spec[columns.Length];
                for (var c = 0; c < columns.Length; c++)
                {
                    var index = c; var values = rows.Select(row => index < row.Count ? row[index] : null);
                    specs[c] = NativeUiTableLayout.Measure(columns[c], values, c, columns.Length);
                    table.Columns[c].HeaderStyle = NativeUiTheme.TableHeader(c == 0, c == columns.Length - 1, values.Any(NativeUiTableLayout.Numeric), _root.ActualTheme);
                }
                for (var r = 0; r < rows.Length; r++) for (var c = 0; c < columns.Length; c++)
                {
                    var value = c < rows[r].Count ? rows[r][c] : null; var cell = currentRows[r].Cells[c]; var slot = currentRows[r].Slots[c]; currentRows[r].Values[c] = value;
                    FrameworkElement child;
                    if (value is NativeUiElement component) child = Node(component, key + "/rows/" + r + "/" + c, depth + 1);
                    else { var text = (slot.Children.Count == 1 ? slot.Children[0] as TextBlock : null) ?? NativeUiComponentTheme.Text("", tabular: true); text.Text = NativeUiTableLayout.CellText(value); text.TextAlignment = NativeUiTableLayout.Numeric(value) ? TextAlignment.Right : TextAlignment.Left; child = text; }
                    var padY = NativeUiTableLayout.PadY(value is NativeUiElement);
                    cell.Padding = new Thickness(NativeUiTableLayout.PadLeft(c), padY, NativeUiTableLayout.PadRight(c, columns.Length), padY);
                    var loose = !NativeUiTableLayout.Wraps(value);
                    if (slot.Loose != loose) { slot.Loose = loose; slot.InvalidateMeasure(); }
                    if (slot.Children.Count != 1 || !ReferenceEquals(slot.Children[0], child)) { Detach(child); slot.Children.Clear(); slot.Children.Add(child); }
                }
                if (!ReferenceEquals(table.ItemsSource, currentRows)) table.ItemsSource = currentRows;
                if (rebuilt || !specs.AsSpan().SequenceEqual(earlier)) tableHost.Replan();
            }; return visual;
        }
        if (type != "Chart") return null;
        var host = new Grid(); var chartVisual = new Visual(host); string previous = "";
        host.ActualThemeChanged += (_, _) => { previous = ""; if (!chartVisual.Disposed && chartVisual.Model.TypeName == "Chart") chartVisual.Apply(chartVisual.Model); };
        chartVisual.Apply = node =>
        {
            var signature = NativeUiValues.ToJson(node.Props)?.ToJsonString() ?? ""; if (signature == previous) return; previous = signature;
            var rows = (P(node, "data") as IReadOnlyList<object?> ?? []).OfType<IReadOnlyDictionary<string, object?>>().ToArray();
            host.Height = Math.Clamp(N(node, "height", 240), 140, 480);
            host.Children.Clear();
            if (rows.Length == 0) { host.Children.Add(NativeUiComponentTheme.Text("暂无图表数据", true)); return; }
            var kind = S(node, "type"); var first = rows[0]; var x = S(node, "x");
            if (x.Length == 0 || !first.ContainsKey(x)) x = first.FirstOrDefault(entry => kind == "scatter" ? entry.Value is double : entry.Value is string).Key ?? first.Keys.First();
            var series = (P(node, "series") as IReadOnlyList<object?>)?.Select(NativeUiValues.Text).ToArray();
            if (series is null || series.Length == 0) series = first.Where(entry => entry.Key != x && entry.Value is double).Select(entry => entry.Key).ToArray();
            series = series.Take(8).ToArray(); if (series.Length == 0) { host.Children.Add(NativeUiComponentTheme.Text("没有数值序列", true)); return; }
            double Value(IReadOnlyDictionary<string, object?> row, string name) { var value = NativeUiValues.Number(row.GetValueOrDefault(name)); return double.IsFinite(value) ? value : 0; }
            var textBrush = ComponentBrush("muted") as SolidColorBrush; var textColor = textBrush?.Color ?? Microsoft.UI.Colors.Gray;
            var labelsPaint = new SolidColorPaint(new SKColor(textColor.R, textColor.G, textColor.B));
            var axisColor = ((SolidColorBrush)ComponentBrush("faint")).Color;
            var axisPaint = new SolidColorPaint(new SKColor(axisColor.R, axisColor.G, axisColor.B));
            var dividerColor = ((SolidColorBrush)ComponentBrush("divider")).Color;
            var gridPaint = new SolidColorPaint(new SKColor(dividerColor.R, dividerColor.G, dividerColor.B, dividerColor.A)) { StrokeThickness = 1 };
            if (kind is "pie" or "donut")
            {
                var pie = new PieChart { Background = ComponentBrush("surface", true), AnimationsSpeed = TimeSpan.Zero, LegendPosition = LegendPosition.Bottom, LegendTextPaint = labelsPaint, LegendTextSize = 12 };
                pie.Series = rows.Select((row, i) => (ISeries)new PieSeries<double> { Name = NativeUiValues.Text(row.GetValueOrDefault(x)), Values = new[] { Math.Max(0, Value(row, series[0])) }, InnerRadius = kind == "donut" ? 55 : 0, Fill = new SolidColorPaint(ChartColor(i)), Stroke = null, DataLabelsFormatter = point => FormatChart(point.Coordinate.PrimaryValue, node), ToolTipLabelFormatter = point => FormatChart(point.Coordinate.PrimaryValue, node) }).ToArray();
                host.Children.Add(pie); return;
            }
            var chart = new CartesianChart { Background = ComponentBrush("surface", true), AnimationsSpeed = TimeSpan.Zero, LegendPosition = series.Length > 1 ? LegendPosition.Bottom : LegendPosition.Hidden, LegendTextPaint = labelsPaint, LegendTextSize = 12 };
            var plots = new List<ISeries>();
            for (var i = 0; i < series.Length; i++)
            {
                var name = series[i]; var values = rows.Select(row => Value(row, name)).ToArray(); var color = ChartColor(i);
                var stroke = new SolidColorPaint(color) { StrokeThickness = 2 }; var fill = new SolidColorPaint(color.WithAlpha(kind == "area" ? (byte)90 : (byte)255));
                ISeries plot = kind switch
                {
                    "scatter" => new ScatterSeries<ObservablePoint> { Name = name, Values = rows.Select(row => new ObservablePoint(Value(row, x), Value(row, name))).ToArray(), Fill = fill, Stroke = null, GeometrySize = 9, YToolTipLabelFormatter = point => FormatChart(point.Coordinate.PrimaryValue, node) },
                    "bar" when B(node, "stacked") => new StackedColumnSeries<double> { Name = name, Values = values, Fill = fill, Stroke = null, YToolTipLabelFormatter = point => FormatChart(point.Coordinate.PrimaryValue, node) },
                    "bar" => new ColumnSeries<double> { Name = name, Values = values, Fill = fill, Stroke = null, YToolTipLabelFormatter = point => FormatChart(point.Coordinate.PrimaryValue, node) },
                    "area" when B(node, "stacked") => new StackedAreaSeries<double> { Name = name, Values = values, Fill = fill, Stroke = stroke, GeometrySize = 0, YToolTipLabelFormatter = point => FormatChart(point.Coordinate.PrimaryValue, node) },
                    _ => new LineSeries<double> { Name = name, Values = values, Fill = kind == "area" ? fill : null, Stroke = stroke, GeometrySize = 6, GeometryFill = new SolidColorPaint(color), GeometryStroke = stroke, LineSmoothness = 0, YToolTipLabelFormatter = point => FormatChart(point.Coordinate.PrimaryValue, node) },
                };
                plots.Add(plot);
            }
            chart.Series = plots;
            chart.XAxes = new[] { new Axis { Labels = kind == "scatter" ? null : rows.Select(row => NativeUiValues.Text(row.GetValueOrDefault(x))).ToArray(), LabelsPaint = axisPaint, SeparatorsPaint = null, TextSize = 12, MinStep = kind == "scatter" ? 0 : 1 } };
            var zeroBaseline = kind is "bar" or "area";
            chart.YAxes = new[] { new Axis { Labeler = value => FormatChart(value, node), LabelsPaint = axisPaint, SeparatorsPaint = gridPaint, TextSize = 12, MinLimit = zeroBaseline && rows.All(row => series.All(name => Value(row, name) >= 0)) ? 0 : null, MaxLimit = zeroBaseline && rows.All(row => series.All(name => Value(row, name) < 0)) ? 0 : null } };
            host.Children.Add(chart);
        }; return chartVisual;
    }
}
