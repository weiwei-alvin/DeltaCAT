using System.Windows;
using System.Windows.Controls;
using DeltaCAT.Desktop.ViewModels;
using DeltaCAT.Domain;
using Microsoft.Win32;

namespace DeltaCAT.Desktop.Views;

public partial class NumericTableReviewView : UserControl
{
    public NumericTableReviewView()
    {
        InitializeComponent();
    }

    private void ApplyRedline_Click(object sender, RoutedEventArgs e)
    {
        SaveDraftForMode(OutputMode.Redline, "numeric-redline-draft.docx");
    }

    private void ApplyTracked_Click(object sender, RoutedEventArgs e)
    {
        SaveDraftForMode(OutputMode.TrackRevisions, "numeric-tracked-draft.docx");
    }

    private void SaveDraftForMode(OutputMode mode, string defaultName)
    {
        if (DataContext is not NumericTableReviewViewModel vm)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = $"Save Numeric/Table {mode} Draft DOCX",
            Filter = "Word Documents (*.docx)|*.docx",
            FileName = defaultName
        };

        if (dialog.ShowDialog() == true)
        {
            vm.ApplyDraft(mode, dialog.FileName);
        }
    }
}
