using System.Windows;
using ModularDiff.Gui.Controls;
using ModularDiff.Presentation.Sync;

namespace ModularDiff.Gui;

/// <summary>The sync history window. Everything in it is the <see cref="SyncHistoryViewModel"/>'s;
/// the window localizes its chrome, reads the journal when it opens, keeps itself open while a
/// restore runs, and closes when asked.</summary>
public partial class SyncHistoryWindow : Window
{
    public SyncHistoryViewModel ViewModel { get; }

    public SyncHistoryWindow(SyncHistoryViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        Loc.Apply(this);   // window title, button tips and column headers: the keys live in the XAML
        Lang.Changed += Relocalize;
        viewModel.Relocalize();
        viewModel.CloseRequested += Close;
        Loaded += async (_, _) => await viewModel.ReloadAsync();
        Closing += (_, e) => { if (viewModel.IsRunning) { e.Cancel = true; viewModel.StopCommand.Execute(null); } };
        Closed += (_, _) => { Lang.Changed -= Relocalize; viewModel.CloseRequested -= Close; viewModel.Closed(); };
    }

    private void Relocalize()
    {
        Loc.Apply(this);
        ViewModel.Relocalize();
    }

    // The entries the smoke runs read and drive the history through; each is the view model's.

    public bool RecoveryAttempted => ViewModel.RecoveryAttempted;

    public System.Collections.ObjectModel.ObservableCollection<RecoveryRowViewModel> Rows => ViewModel.Entries;

    public Task ReloadAsync() => ViewModel.ReloadAsync();

    public Task PreviewSelectedAsync() => ViewModel.PreviewSelectedAsync();

    public Task RestoreSelectedAsync() => ViewModel.RestoreSelectedAsync();
}
