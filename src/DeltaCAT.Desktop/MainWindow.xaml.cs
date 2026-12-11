using System.Windows;
using System.Windows.Controls;
using DeltaCAT.Desktop.Services;
using DeltaCAT.Desktop.ViewModels;
using Microsoft.Win32;

namespace DeltaCAT.Desktop;

public partial class MainWindow : Window
{
    public MainShellViewModel Shell { get; }
    public MainImportViewModel ViewModel => Shell.ImportViewModel;
    public WorkbenchViewModel Workbench => Shell.WorkbenchViewModel;
    public RelayCommand FocusSearchCommand { get; }

    public MainWindow(MainImportViewModel viewModel)
        : this(new MainShellViewModel(DesktopServiceFactory.CreateImportOrchestrator(), viewModel))
    {
    }

    public MainWindow(MainShellViewModel shellViewModel)
    {
        Shell = shellViewModel;
        FocusSearchCommand = new RelayCommand(_ =>
        {
            if (Shell.IsWorkbenchActive)
            {
                WorkbenchPanel.FocusSearchBox();
            }
        });

        InitializeComponent();
        DataContext = shellViewModel;
    }

    private void BrowseWorkspace_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Batch Workspace Directory"
        };
        if (dialog.ShowDialog(this) == true)
        {
            ViewModel.WorkspacePath = dialog.FolderName;
        }
    }

    private void BrowseRoleDocx_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string role })
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = $"Select DOCX for {role}",
            Filter = "Word Documents (*.docx)|*.docx|All Files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        switch (role)
        {
            case "old_zh": ViewModel.OldZhPath = dialog.FileName; break;
            case "new_zh": ViewModel.NewZhPath = dialog.FileName; break;
            case "old_en": ViewModel.OldEnPath = dialog.FileName; break;
            case "comparison": ViewModel.ComparisonPath = dialog.FileName; break;
        }
    }
}
