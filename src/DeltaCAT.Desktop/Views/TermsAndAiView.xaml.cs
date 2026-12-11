using System.Windows;
using System.Windows.Controls;
using DeltaCAT.Desktop.ViewModels;
using Microsoft.Win32;

namespace DeltaCAT.Desktop.Views;

public partial class TermsAndAiView : UserControl
{
    public TermsAndAiView()
    {
        InitializeComponent();
    }

    private void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not TermsAndAiViewModel vm)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export Pending-Terms.csv (UTF-8 BOM)",
            Filter = "CSV Files (*.csv)|*.csv",
            FileName = "Pending-Terms.csv"
        };

        if (dialog.ShowDialog() == true)
        {
            vm.ExportPendingTermsCsv(dialog.FileName);
        }
    }
}
