using System.Windows.Controls;

namespace DeltaCAT.Desktop.Views;

public partial class WorkbenchView : UserControl
{
    public WorkbenchView()
    {
        InitializeComponent();
    }

    public void FocusSearchBox()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void DiffQueueList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DiffQueueList.SelectedItem is not null)
        {
            DiffQueueList.ScrollIntoView(DiffQueueList.SelectedItem);
        }
    }
}
