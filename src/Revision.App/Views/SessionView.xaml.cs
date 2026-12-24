using System.Windows;
using System.Windows.Controls;
using Revision.App.ViewModels;
namespace Revision.App.Views;

public partial class SessionView : UserControl
{
    SessionVM? _v;
    public SessionView() { InitializeComponent(); DataContextChanged += (_, _) => { if (_v != null) { _v.PropertyChanged -= On; _v.Committing -= Q.Commit; } _v = DataContext as SessionVM; if (_v != null) { _v.PropertyChanged += On; _v.Committing += Q.Commit; } Layout(); }; SizeChanged += (_, _) => Layout(); Unloaded += (_, _) => { if (_v != null) { _v.PropertyChanged -= On; _v.Committing -= Q.Commit; } }; }
    void On(object? s, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName is nameof(SessionVM.Current)) { Scroll.ScrollToTop(); Stim.ScrollToTop(); Layout(); } else if (e.PropertyName is nameof(SessionVM.ToolsOpen) or nameof(SessionVM.ListOpen) or nameof(SessionVM.CanSubmit)) Layout(); else if (e.PropertyName == nameof(SessionVM.Dialog) && _v!.Dialog != null) Dispatcher.BeginInvoke(() => Ok.Focus(), System.Windows.Threading.DispatcherPriority.Input); }
    /// <summary>Side panels give way first on small screens; shared information stays visible beside or above the parts.</summary>
    void Layout()
    {
        if (_v == null) return; double w = ActualWidth; ToolPane.Visibility = _v.ToolsOpen ? Visibility.Visible : Visibility.Collapsed; ListPane.Visibility = _v.ListOpen && w >= (_v.ToolsOpen ? 1040 : 780) ? Visibility.Visible : Visibility.Collapsed; SubNext.Visibility = _v.CanSubmit && w > 860 ? Visibility.Visible : Visibility.Collapsed; ReportBtn.Content = w > 1000 ? "Report issue" : "Report";
        bool split = _v.Current?.SplitStimulus == true; double main = w - (ListPane.Visibility == Visibility.Visible ? 176 : 0) - (_v.ToolsOpen ? 330 : 0); bool side = split && main >= 940; Stim.Visibility = Split.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        SL.Width = side ? new GridLength(0.8, GridUnitType.Star) : new GridLength(0); SL.MinWidth = side ? 260 : 0; SM.Width = new GridLength(side ? 5 : 0); ST.Height = split && !side ? new GridLength(Math.Max(110, ActualHeight * 0.38)) : new GridLength(0); SH.Height = new GridLength(split && !side ? 5 : 0);
        Grid.SetColumn(Stim, side ? 0 : 0); Grid.SetColumnSpan(Stim, side ? 1 : 3); Grid.SetRow(Stim, side ? 0 : 0); Grid.SetRowSpan(Stim, side ? 3 : 1); Grid.SetColumn(Split, side ? 1 : 0); Grid.SetColumnSpan(Split, side ? 1 : 3); Grid.SetRow(Split, side ? 0 : 1); Grid.SetRowSpan(Split, side ? 3 : 1); Split.ResizeDirection = side ? GridResizeDirection.Columns : GridResizeDirection.Rows;
    }
}
