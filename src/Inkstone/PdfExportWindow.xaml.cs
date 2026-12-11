using System.Windows;

namespace Inkstone;

public partial class PdfExportWindow : Window
{
    public bool Landscape => OrientationBox.SelectedIndex == 1;

    public PdfExportWindow(bool landscape = false)
    {
        InitializeComponent();
        OrientationBox.SelectedIndex = landscape ? 1 : 0;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
