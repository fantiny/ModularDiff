using System.Windows;
using ModularDiff.Gui.Controls;
using ModularDiff.Presentation.Sync;

namespace ModularDiff.Gui;

/// <summary>The sync preview window. Everything in it is the <see cref="SyncPreviewViewModel"/>'s;
/// the window localizes its chrome, keeps itself open while the sync runs, and closes when asked.</summary>
public partial class SyncPreviewWindow : Window
{
    public SyncPreviewViewModel ViewModel { get; }

    public SyncPreviewWindow(SyncPreviewViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        Loc.Apply(this);   // window title, button tips and column headers: the keys live in the XAML
        Lang.Changed += Relocalize;
        viewModel.CloseRequested += Close;
        Closing += (_, e) => { if (viewModel.IsRunning) { e.Cancel = true; viewModel.StopCommand.Execute(null); } };
        Closed += (_, _) => { Lang.Changed -= Relocalize; viewModel.CloseRequested -= Close; viewModel.Dispose(); };
    }

    private void Relocalize()
    {
        Loc.Apply(this);
        ViewModel.Relocalize();
    }

    // The entries the smoke runs read and drive the preview through; each is the view model's.

    /// <summary>测试/程序化入口:与 ▶ 按钮同一执行入口。</summary>
    public Task ExecuteAsync() => ViewModel.RunAsync();

    public System.Collections.ObjectModel.ObservableCollection<SyncPreviewRowViewModel> Rows => ViewModel.Rows;
}
