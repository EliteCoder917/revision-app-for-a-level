using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Revision.App.ViewModels;
using Revision.Core.Analytics;
using Revision.Core.Content;
using Revision.Core.Maths;
using Revision.Core.Scoring;
namespace Revision.App.Controls;

/// <summary>Builds the native controls for one question and keeps answers beside their prompts.</summary>
public sealed class QuestionView : UserControl
{
    QuestionVM? _q; readonly Dictionary<string, StackPanel> _feedback = []; readonly List<MathEditor> _editors = [];
    public QuestionView() { DataContextChanged += (_, _) => Attach(); Unloaded += (_, _) => Commit(); }
    void Attach() { Commit(); if (_q != null) _q.Refreshed -= Refresh; _q = DataContext as QuestionVM; if (_q != null) _q.Refreshed += Refresh; Build(); }
    /// <summary>Finishes half-typed tokens before saving or submitting.</summary>
    public void Commit() { foreach (var e in _editors) e.Commit(); }

    void Build()
    {
        _feedback.Clear(); _editors.Clear(); if (_q is not { } q) { Content = null; return; }
        var body = new StackPanel(); if (q.Question.AsPrinted) body.Children.Add(Ui.Text("This question is shown exactly as printed in the paper.", 13, "Muted")); foreach (var p in q.Question.Parts) Part(body, p, 0, q.Question.Parts.Count == 1 && p.Label == ""); if (q.SplitStimulus) { Content = body; return; }
        var all = new StackPanel(); if (q.Question.Stimulus.Count > 0) { var s = BlockView.Build(q.Question.Stimulus, q.Asset); s.Margin = new Thickness(0, 0, 0, 14); all.Children.Add(s); } all.Children.Add(body); Content = all;
    }

    void Part(StackPanel into, Part p, int depth, bool solo)
    {
        var col = new StackPanel(); if (p.Blocks.Count > 0) col.Children.Add(BlockView.Build(p.Blocks, _q!.Asset));
        if (p.Parts is { Count: > 0 }) foreach (var c in p.Parts) Part(col, c, depth + 1, false);
        else if (p.Scorable) { var a = Answer(p); a.Margin = new Thickness(0, 12, 0, 0); col.Children.Add(a); var m = Ui.Text($"{p.Marks} mark{(p.Marks == 1 ? "" : "s")}", 13, "Muted"); m.HorizontalAlignment = HorizontalAlignment.Right; m.Margin = new Thickness(0, 6, 0, 0); col.Children.Add(m); var f = new StackPanel(); _feedback[p.Id] = f; col.Children.Add(f); Feedback(p, f); }
        if (solo) { into.Children.Add(col); return; }
        var g = new Grid { Margin = new Thickness(0, into.Children.Count > 0 ? 18 : 6, 0, 0) }; g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 36 }); g.ColumnDefinitions.Add(new ColumnDefinition()); var l = Ui.Text(p.Label, 16, bold: true); l.Margin = new Thickness(0, 1, 8, 0); Grid.SetColumn(col, 1); g.Children.Add(l); g.Children.Add(col); into.Children.Add(g);
    }

    MathEditor Editor(Part p, bool maths, int lines, string hint)
    { var r = _q!.Response(p.Id); var e = new MathEditor { MinLines = lines, Placeholder = hint, AccessibleName = $"Answer to question {_q.Question.Number} {p.Label}".Trim() }; if (r.Document != null) e.Json = r.Document; else e.Model.Load(AnswerDocument.Empty(maths)); e.IsEnabled = !_q.Locked; e.Edited += () => _q.Update(p.Id, x => x.Document = e.Model.Doc.IsBlank ? null : e.Json); System.Windows.Automation.AutomationProperties.SetAutomationId(e, "answer-" + p.Id); _editors.Add(e); return e; }

    FrameworkElement Answer(Part p)
    {
        var q = _q!; var s = p.Response!; var r = q.Response(p.Id); bool on = !q.Locked;
        switch (s.Type)
        {
            case ResponseType.Single:
            {
                var c = new StackPanel(); foreach (var o in s.Options!) { var b = new RadioButton { GroupName = "g" + p.Id + GetHashCode(), Content = Opt(o), IsChecked = r.Choices?.Contains(o.Id) == true, IsEnabled = on }.Named($"{o.Id}. {InlineText.Plain(o.Blocks.FirstOrDefault()?.Text ?? "diagram")}"); b.SetResourceReference(StyleProperty, "OptionRadio"); System.Windows.Automation.AutomationProperties.SetAutomationId(b, $"option-{p.Id}-{o.Id}"); b.Checked += (_, _) => q.Update(p.Id, x => x.Choices = [o.Id]); c.Children.Add(b); } return c;
            }
            case ResponseType.Multi:
            {
                var c = new StackPanel(); var boxes = new List<CheckBox>(); var note = Ui.Text("", 13, "Muted"); void Sync() { int n = boxes.Count(b => b.IsChecked == true); note.Text = $"Choose {s.Choose}. {n} chosen."; foreach (var b in boxes) b.IsEnabled = on && (b.IsChecked == true || n < s.Choose); }
                foreach (var o in s.Options!) { var b = new CheckBox { Content = Opt(o), IsChecked = r.Choices?.Contains(o.Id) == true, DataContext = o.Id }.Named($"{o.Id}. {InlineText.Plain(o.Blocks.FirstOrDefault()?.Text ?? "diagram")}"); b.SetResourceReference(StyleProperty, "OptionCheck"); boxes.Add(b); c.Children.Add(b); b.Click += (_, _) => { q.Update(p.Id, x => x.Choices = boxes.Where(z => z.IsChecked == true).Select(z => (string)z.DataContext).ToList()); Sync(); }; }
                Sync(); c.Children.Add(note); return c;
            }
            case ResponseType.Numeric:
            {
                var e = Editor(p, true, Math.Max(1, s.Lines), p.Marks > 1 ? "Show your working, with the final answer on the last line" : "Type a number"); if (s.UnitChoices is not { Count: > 0 }) { if (s.Unit == null) return e; var d = new DockPanel(); var u = Ui.Text(s.Unit, 16); u.Margin = new Thickness(10, 0, 0, 0); u.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(u, Dock.Right); d.Children.Add(u); d.Children.Add(e); return d; }
                var cb = new ComboBox { ItemsSource = s.UnitChoices, SelectedItem = r.Unit, MinWidth = 110, IsEnabled = on, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 0, 0) }.Named("Unit"); cb.SelectionChanged += (_, _) => q.Update(p.Id, x => x.Unit = cb.SelectedItem as string); var dp = new DockPanel(); DockPanel.SetDock(cb, Dock.Right); dp.Children.Add(cb); dp.Children.Add(e); return dp;
            }
            case ResponseType.Maths: return Photos(p, Editor(p, true, Math.Max(2, s.Lines), "Type your working"));
            case ResponseType.Working: return Photos(p, Editor(p, true, Math.Max(4, s.Lines), "Type your working, one step per line"));
            case ResponseType.Short: return Editor(p, false, 1, "Type a short answer");
            case ResponseType.Table: return Grid_(p, s, r, on);
            case ResponseType.Drawing: { var ink = new InkPad(s.Background == null ? null : BlockView.Bitmap(q.Asset(s.Background))) { IsEnabled = on, Data = r.Ink }; ink.Edited += () => q.Update(p.Id, x => x.Ink = ink.Data); return Photos(p, ink); }
            default: return Photos(p, Editor(p, false, Math.Clamp(s.Lines == 0 ? p.Marks * 2 : s.Lines, 3, 14), "Write your answer. Press Ctrl+M to add maths"));
        }
    }
    static Expander Fold(string title, UIElement body) { var e = new Expander { Header = title, Content = body, Margin = new Thickness(-4, 6, 0, 0) }; e.SetResourceReference(StyleProperty, "Fold"); return e; }
    FrameworkElement Opt(Option o) { var g = new DockPanel(); var l = Ui.Text(o.Id, 15, bold: true); l.Margin = new Thickness(0, 1, 12, 0); g.Children.Add(l); var b = BlockView.Build(o.Blocks, _q!.Asset, 15.5); foreach (var t in b.Children.OfType<RichTextBox>()) { t.Focusable = false; t.IsHitTestVisible = false; } g.Children.Add(b); return g; }
    FrameworkElement Photos(Part p, FrameworkElement main)
    { var q = _q!; var r = q.Response(p.Id); if (q.Locked && r.Attachments is not { Count: > 0 }) return main; var ph = new PhotoBox(r.Attachments, q.AddPhoto, q.Photo) { IsEnabled = !q.Locked }; ph.Edited += () => q.Update(p.Id, x => x.Attachments = ph.Ids.Count > 0 ? [.. ph.Ids] : null); return Ui.Col(10, main, ph); }
    FrameworkElement Grid_(Part p, ResponseSpec s, StudentResponse r, bool on)
    {
        var g = new Grid { HorizontalAlignment = HorizontalAlignment.Left }; int cols = s.Grid!.Max(x => x.Count); for (int c = 0; c < cols; c++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 110 }); var vals = s.Grid.Select((x, i) => x.Select((_, j) => r.Grid?.ElementAtOrDefault(i)?.ElementAtOrDefault(j)).ToList()).ToList();
        for (int i = 0; i < s.Grid.Count; i++) { g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); for (int j = 0; j < s.Grid[i].Count; j++) { int a = i, b = j; UIElement e; if (s.Grid[i][j] is { } t) e = new Border { Child = BlockView.CellText(t, 15, i == 0), Padding = new Thickness(10, 8, 10, 8) }; else { var x = new TextBox { Text = vals[i][j] ?? "", MinWidth = 100, FontSize = 15, Margin = new Thickness(4), IsReadOnly = !on }.Named($"Row {i + 1}, column {j + 1}"); x.TextChanged += (_, _) => { vals[a][b] = x.Text; q_Update(); }; e = x; } var bd = new Border { Child = e, BorderThickness = new Thickness(j == 0 ? 1 : 0, i == 0 ? 1 : 0, 1, 1) }.Res(Border.BorderBrushProperty, "Line"); Grid.SetRow(bd, i); Grid.SetColumn(bd, j); g.Children.Add(bd); } }
        void q_Update() => _q!.Update(p.Id, x => x.Grid = vals.Select(v => v.ToList()).ToList()); return new ScrollViewer { Content = g, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    void Refresh(bool rebuild) { if (rebuild) { Build(); return; } foreach (var p in _q!.Question.Leaves()) if (_feedback.TryGetValue(p.Id, out var f)) Feedback(p, f); }

    void Feedback(Part p, StackPanel f)
    {
        f.Children.Clear(); var q = _q!; var st = q.State(p.Id);
        if (!q.Submitted) { if (p.Hints is { Count: > 0 } && q.HintsAllowed) { int shown = 0; var list = new StackPanel(); Button b = null!; b = Ui.Button("Show a hint", () => { q.UseHint(); list.Children.Add(Ui.Text(p.Hints[shown++], 14)); if (shown >= p.Hints.Count) b.Visibility = Visibility.Collapsed; else b.Content = "Show another hint"; }, "Link"); b.HorizontalAlignment = HorizontalAlignment.Left; f.Children.Add(list); f.Children.Add(b); } return; }
        if (!q.FeedbackVisible) { var t = Ui.Text(st.State is PartState.Marked or PartState.NeedsReview ? "Saved. You'll see marks when you finish the paper." : "Saved. Marking will finish in the background.", 13.5, "Muted"); t.Margin = new Thickness(0, 6, 0, 0); f.Children.Add(t); return; }
        var m = st.Result; var c = new StackPanel(); string head; string ink = "Muted";
        if (st.State == PartState.Marked && m != null) { head = $"{m.Awarded} out of {m.Max}"; ink = m.Awarded == m.Max ? "Good" : m.Awarded == 0 ? "Bad" : "Warn"; }
        else head = st.State switch { PartState.Marking => "Marking now", PartState.NeedsReview => "Needs your review", _ => q.AiOn ? "Queued for marking" : "Ready for you to mark" };
        c.Children.Add(Ui.Text(head, 16, ink, true)); if (m != null && st.State == PartState.Marked) c.Children.Add(Ui.Text(m.Source switch { MarkSource.Ai => "Marked by AI. Check it against the scheme if it looks wrong.", MarkSource.Self => "You marked this.", MarkSource.Manual => "Marked by hand.", MarkSource.Unanswered => "Left blank.", _ => "Marked automatically." }, 13, "Muted"));
        if (st.State is not PartState.Marked && (m?.ReviewReason ?? st.Error) is { } why) c.Children.Add(Ui.Text(why, 13.5, "Muted")); if (m?.Feedback is { Length: > 0 } fb && m.Source != MarkSource.Unanswered) { var t = Ui.Text(fb, 14.5); t.Margin = new Thickness(0, 6, 0, 0); c.Children.Add(t); }
        var sch = p.Scheme!; var ed = new StackPanel(); var ticks = new List<(Criterion c, CheckBox b)>(); var labelled = q.Question.Provenance == Provenance.PastPaper ? "Mark scheme" : q.Question.Provenance == Provenance.Generated ? "Mark scheme (AI generated)" : "Mark scheme";
        bool review = st.State != PartState.Marked; TextBox? level = null;
        foreach (var x in sch.Criteria) { var got = m?.Criteria.FirstOrDefault(z => z.Id == x.Id); var b = new CheckBox { IsChecked = got is { Awarded: > 0 }, Content = BlockView.CellText($"{x.Text}  ({x.Marks})", 14), Margin = new Thickness(0, 3, 0, 3), VerticalContentAlignment = VerticalAlignment.Top }.Named(x.Text); ticks.Add((x, b)); ed.Children.Add(b); if (got?.Evidence is { Length: > 0 } ev) { var t = Ui.Text("From your answer: “" + ev + "”", 13, "Muted"); t.Margin = new Thickness(28, 0, 0, 4); ed.Children.Add(t); } if (got?.Missed is { Length: > 0 } ms) { var t = Ui.Text(ms, 13, "Muted"); t.Margin = new Thickness(28, 0, 0, 4); ed.Children.Add(t); } }
        foreach (var l in sch.Levels ?? []) ed.Children.Add(Ui.Text($"Level {l.Level} ({l.Min} to {l.Max}): {l.Text}", 14)); if (sch.Levels is { Count: > 0 } || sch.Criteria.Count == 0) { level = new TextBox { Width = 70, Text = m is { NeedsReview: false } ? m.Awarded.ToString() : "" }.Named("Mark"); ed.Children.Add(Ui.Row(8, Ui.Text($"Mark out of {p.Marks}", 14), level)); }
        if (sch.Choices != null) ed.Children.Add(Ui.Text("Answer: " + string.Join(", ", sch.Choices), 14)); if (sch.Value != null) ed.Children.Add(Ui.Text($"Answer: {Calculator.Format(sch.Value.Value)} {sch.Unit}", 14)); if (sch.Expression != null) ed.Children.Add(new MathView { Linear = sch.Expression, HorizontalAlignment = HorizontalAlignment.Left }); if (!string.IsNullOrEmpty(sch.Notes)) ed.Children.Add(BlockView.Rich(sch.Notes, 14)); if (sch.Printed is { Count: > 0 }) ed.Children.Add(BlockView.Build(sch.Printed, q.Asset, 14));
        var cause = new ComboBox { ItemsSource = Enum.GetValues<LossCause>().Where(x => x != LossCause.Unanswered).Select(Recommender.CauseName).ToList(), SelectedIndex = m?.Causes is { Count: > 0 } cs && cs[0] != LossCause.Unanswered ? (int)cs[0] - 1 : (int)LossCause.Other - 1, MinWidth = 200 }.Named("Why marks were lost"); var err = Ui.Text("", 13, "Bad");
        ed.Children.Add(Ui.Row(8, Ui.Text("If marks were lost, why?", 13.5, "Muted"), cause)); var save = Ui.Button(review ? "Save my marks" : "Change this mark", () => { int? lm = null; if (level != null) { if (!int.TryParse(level.Text, out var v) || v < 0 || v > p.Marks) { err.Text = $"Enter a whole number from 0 to {p.Marks}."; return; } lm = v; } q.SelfMark(p, ticks.Select(t => new CriterionMark { Id = t.c.Id, Awarded = t.b.IsChecked == true ? t.c.Marks : 0 }).ToList(), lm, (LossCause)(cause.SelectedIndex + 1)); }, review ? "Primary" : "Quiet"); save.HorizontalAlignment = HorizontalAlignment.Left; save.Margin = new Thickness(0, 8, 0, 0); ed.Children.Add(err); ed.Children.Add(save);
        if (review) { var t = Ui.Text($"{labelled}: {(sch.Criteria.Count > 0 ? "tick each point your answer covers." : "compare your answer with it and enter your mark.")}", 13.5, "Muted"); t.Margin = new Thickness(0, 8, 0, 2); c.Children.Add(t); c.Children.Add(ed); } else c.Children.Add(Fold(labelled, ed));
        if (sch.Solution is { Count: > 0 } || m?.Explanation is { Length: > 0 }) { var w = new StackPanel(); if (sch.Solution is { Count: > 0 }) w.Children.Add(BlockView.Build(sch.Solution, q.Asset, 15)); if (m?.Explanation is { Length: > 0 } ex) w.Children.Add(Ui.Col(2, Ui.Text("AI explanation", 13, "Muted"), BlockView.Rich(ex, 14.5))); c.Children.Add(Fold("Worked solution", w)); }
        var card = Ui.Card(c); card.Margin = new Thickness(0, 10, 0, 0); System.Windows.Automation.AutomationProperties.SetLiveSetting(card, System.Windows.Automation.AutomationLiveSetting.Polite); f.Children.Add(card);
    }
}
