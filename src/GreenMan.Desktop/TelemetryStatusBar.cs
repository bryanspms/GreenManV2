using Avalonia;
using Avalonia.Media;
using Avalonia.Controls;
using System.Windows;

namespace GreenMan.Desktop
{
    public class TelemetryStatusBar : UserControl
    {
        public TelemetryStatusBar()
        {
            // Initialize the telemetry status bar
            this.Width = 200;
            this.Height = 20;
            this.Background = Brushes.White;
            this.BorderBrush = Brushes.Gray;
            this.BorderThickness = new Thickness(1);
            this.Content = "Last: 1.42s | CPU: 14% · 49°C | GPU: 8% · 42°C";
        }

        // Properties for telemetry status bar
        public string LastElapsedTime { get; set; } = "Last: 1.42s";
        public string CpuUsage { get; set; } = "CPU: 14%";
        public string CpuTemperature { get; set; } = "49°C";
        public string GpuUsage { get; set; } = "GPU: 8%";
        public string GpuTemperature { get; set; } = "42°C";

        // Method to update the telemetry status bar
        public void UpdateTelemetry()
        {
            // Update telemetry status bar UI
            // This would be implemented with actual UI updates
            this.Content = "Last: " + LastElapsedTime + " | " + CpuUsage + " · " + CpuTemperature + " | " + GpuUsage + " · " + GpuTemperature;
        }
    }
}