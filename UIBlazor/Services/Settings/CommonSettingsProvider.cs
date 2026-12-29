using System.Globalization;

namespace UIBlazor.Services.Settings;

public class CommonSettingsProvider(
    ILocalStorageService storage,
    ILogger<CommonSettingsProvider> logger)
    : BaseSettingsProvider<CommonOptions>(storage, logger, "CommonSettings"), ICommonSettingsProvider
{
    protected override async Task AfterInitAsync()
    {
        if (Current.Culture.Length != 5)
        {
            // Превратит "en" в "en-US", "ru" в "ru-RU" на основе системных данных
            Current.Culture = CultureInfo.CreateSpecificCulture(Current.Culture).Name;
        }
    }

    public override async Task ResetAsync()
    {
        Current.ToolTimeoutMs = ToolTimeout.DefaultCommandMs;
        Current.HttpTimeoutSec = 100;
        Current.ToolCallExpandedByDefault = false;
        await SaveAsync();
    }
}