using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using WinContainers_App.Services;

namespace WinContainers_App.Converters;

/// <summary>Maps Build from Dockerfile dialog status kinds to InfoBar severity.</summary>
public sealed class ImageBuildStatusSeverityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is ImageBuildDialogStatusKind kind
            ? kind switch
            {
                ImageBuildDialogStatusKind.Success => InfoBarSeverity.Success,
                ImageBuildDialogStatusKind.Cancelled => InfoBarSeverity.Informational,
                _ => InfoBarSeverity.Error
            }
            : InfoBarSeverity.Informational;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
