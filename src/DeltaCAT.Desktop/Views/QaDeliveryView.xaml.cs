using System.IO;
using System.Windows;
using System.Windows.Controls;
using DeltaCAT.Desktop.ViewModels;
using Microsoft.Win32;

namespace DeltaCAT.Desktop.Views;

public partial class QaDeliveryView : UserControl
{
    public QaDeliveryView()
    {
        InitializeComponent();
    }

    private void PublishBundle_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not QaDeliveryViewModel vm)
        {
            return;
        }

        var dialog = new OpenFolderDialog
        {
            Title = "Select Delivery Bundle Output Folder"
        };

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            vm.PublishDeliveryBundle(dialog.FolderName);
        }
    }

    private void LinkWordTrace_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not QaDeliveryViewModel vm)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Select Windows Word COM Verification JSON (word-check.json)",
            Filter = "JSON Files (*.json)|*.json|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog() == true && File.Exists(dialog.FileName))
        {
            vm.AttachWordCheckJson(dialog.FileName);
        }
    }
}
