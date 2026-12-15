using System.Windows;

namespace LogGrokX
{
    public partial class SupportWindow
    {
        public SupportWindow(SupportViewModel viewModel)
        {
            DataContext = viewModel;
            InitializeComponent();
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
