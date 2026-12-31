using Avalonia;
using Avalonia.Media;
using Avalonia.Controls;
using System.Windows;

namespace GreenMan.Desktop
{
    public class ModeToggle : UserControl
    {
        public ModeToggle()
        {
            // Initialize the mode toggle
            this.Width = 200;
            this.Height = 30;
            this.Background = Brushes.White;
            this.BorderBrush = Brushes.Gray;
            this.BorderThickness = new Thickness(1);
            this.Content = "Chat Mode";
        }

        // Properties for mode toggle
        public string SelectedMode { get; set; } = "Chat";

        // Method to toggle between Chat Mode and Assistant Mode
        public void ToggleMode()
        {
            if (SelectedMode == "Chat")
            {
                SelectedMode = "Assistant";
                this.Content = "Assistant Mode";
            }
            else
            {
                SelectedMode = "Chat";
                this.Content = "Chat Mode";
            }
        }

        // Method to update the UI based on selected mode
        public void UpdateUI()
        {
            // Update UI based on selected mode
            // This would be implemented with actual UI updates
        }
    }
}