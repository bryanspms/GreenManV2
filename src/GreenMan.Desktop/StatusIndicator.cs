using Avalonia;
using Avalonia.Media;
using Avalonia.Controls;
using System.Windows;

namespace GreenMan.Desktop
{
    public class StatusIndicator : UserControl
    {
        public StatusIndicator()
        {
            // Initialize the status indicator
            this.Width = 20;
            this.Height = 20;
            this.Background = Brushes.Green;
            this.BorderBrush = Brushes.Black;
            this.BorderThickness = new Thickness(1);
        }

        // Properties for status indicator
        public string Status { get; set; } = "Local";

        // Method to update the status indicator
        public void UpdateStatus(string status)
        {
            switch (status)
            {
                case "Local":
                    this.Background = Brushes.Green;
                    this.Status = "Local";
                    break;
                case "Cloud":
                    this.Background = Brushes.Blue;
                    this.Status = "Cloud";
                    break;
                case "Offline":
                    this.Background = Brushes.Red;
                    this.Status = "Offline";
                    break;
            }
        }
    }
}