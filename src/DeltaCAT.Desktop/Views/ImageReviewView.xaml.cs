using System.IO;
using System.Windows;
using System.Windows.Controls;
using DeltaCAT.Desktop.ViewModels;
using Microsoft.Win32;

namespace DeltaCAT.Desktop.Views;

public partial class ImageReviewView : UserControl
{
    public ImageReviewView()
    {
        InitializeComponent();
    }

    private void BrowseSourceDocx_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ImageReviewViewModel vm)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Open DOCX for Image Review",
            Filter = "Word Documents (*.docx)|*.docx",
            InitialDirectory = Directory.Exists(vm.DefaultBrowseDirectory) ? vm.DefaultBrowseDirectory : string.Empty
        };

        if (dialog.ShowDialog() == true)
        {
            vm.LoadDocument(dialog.FileName);
        }
    }

    private void BrowseReplacementImage_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ImageReviewViewModel vm)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Select Replacement Image (PNG / JPEG / GIF / BMP / TIFF)",
            Filter = "Supported Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.tif;*.tiff|All Files (*.*)|*.*",
            InitialDirectory = Directory.Exists(vm.DefaultBrowseDirectory) ? vm.DefaultBrowseDirectory : string.Empty
        };

        if (dialog.ShowDialog() == true)
        {
            vm.StageReplacementImage(dialog.FileName);
        }
    }

    private void ApplyConfirmed_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ImageReviewViewModel vm)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Save DOCX with Confirmed Image Replacements",
            Filter = "Word Documents (*.docx)|*.docx",
            FileName = "image-replaced.docx",
            InitialDirectory = Directory.Exists(vm.DefaultBrowseDirectory) ? vm.DefaultBrowseDirectory : string.Empty
        };

        if (dialog.ShowDialog() == true)
        {
            vm.ApplyConfirmedReplacements(dialog.FileName);
        }
    }
}
