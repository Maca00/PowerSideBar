using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PowerSideBar.Models;
using PowerSideBar.Services;

namespace PowerSideBar.ViewModels;

public partial class WeatherViewModel : ObservableObject, IDisposable
{
    private readonly WeatherService _weatherService;
    private double _latitude;
    private double _longitude;
    private string _timezone;
    private string _temperatureUnit = "celsius";
    private CancellationTokenSource? _refreshCts;
    private int _refreshGeneration;
    private bool _disposed;

    [ObservableProperty]
    private string _cityName = string.Empty;

    [ObservableProperty]
    private string _currentDateLabel = string.Empty;

    [ObservableProperty]
    private string _currentDateSubtitle = string.Empty;

    [ObservableProperty]
    private string _currentTemp = "--°";

    [ObservableProperty]
    private string _currentTempMin = string.Empty;

    [ObservableProperty]
    private double _currentTempMaxValue;

    [ObservableProperty]
    private double _currentTempMinValue;

    [ObservableProperty]
    private bool _isFahrenheit;

    [ObservableProperty]
    private string _currentConditionIcon = "pack://application:,,,/Assets/Weather/Weather Icon-8.png";

    [ObservableProperty]
    private string _currentConditionLabel = string.Empty;

    [ObservableProperty]
    private string _currentWind = string.Empty;

    [ObservableProperty]
    private string _currentWindGusts = string.Empty;

    [ObservableProperty]
    private double _currentWindArrowAngle;

    [ObservableProperty]
    private string _currentPrecipitation = string.Empty;

    [ObservableProperty]
    private bool _hasCurrentPrecipitation;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _hasData;

    public ObservableCollection<DailyForecast> Forecasts { get; } = new();

    public WeatherViewModel(
        WeatherService weatherService,
        double latitude, double longitude,
        string timezone, string cityName,
        string temperatureUnit = "celsius")
    {
        _weatherService = weatherService;
        _latitude = latitude;
        _longitude = longitude;
        _timezone = timezone;
        CityName = cityName;
        _temperatureUnit = WeatherService.NormalizeTemperatureUnit(temperatureUnit);
        IsFahrenheit = _temperatureUnit == "fahrenheit";
    }

    /// <summary>Updates location/unit used by the next Refresh (e.g. after settings save).</summary>
    public void UpdateLocation(
        double latitude, double longitude, string timezone, string cityName,
        string temperatureUnit = "celsius")
    {
        // Cancel any in-flight fetch so it cannot re-apply / re-cache stale unit data.
        CancelRefresh();

        _latitude = latitude;
        _longitude = longitude;
        _timezone = timezone;
        CityName = cityName;
        // Keep IsFahrenheit on the currently displayed values until the matching
        // response is applied (avoids color flash with old °C numbers).
        _temperatureUnit = WeatherService.NormalizeTemperatureUnit(temperatureUnit);
        _weatherService.ClearCache();
        IsLoading = false;
    }

    private void CancelRefresh()
    {
        _refreshGeneration++;
        if (_refreshCts == null)
            return;

        try { _refreshCts.Cancel(); }
        catch (ObjectDisposedException) { /* already disposed */ }
        _refreshCts.Dispose();
        _refreshCts = null;
    }

    [RelayCommand]
    private async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) return;

        CancelRefresh();

        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _refreshCts = cts;
        var generation = _refreshGeneration;
        var unit = _temperatureUnit;

        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var forecasts = await _weatherService.GetForecastAsync(
                _latitude, _longitude, _timezone, unit, cts.Token);

            if (!TryApplyForecasts(forecasts, unit, generation))
                return;
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer refresh or shutdown.
        }
        catch
        {
            if (generation != _refreshGeneration)
                return;

            ErrorMessage = Loc.T("weather.load_error");
            HasData = false;
        }
        finally
        {
            if (generation == _refreshGeneration)
            {
                IsLoading = false;
                if (ReferenceEquals(_refreshCts, cts))
                {
                    _refreshCts.Dispose();
                    _refreshCts = null;
                }
            }
        }
    }

    /// <summary>
    /// Applies forecast data only if this refresh is still the current generation.
    /// Numeric temps are assigned before IsFahrenheit so brushes never briefly
    /// reinterpret old values under the new unit.
    /// </summary>
    private bool TryApplyForecasts(List<DailyForecast> forecasts, string unit, int generation)
    {
        if (generation != _refreshGeneration)
            return false;

        var fahrenheit = unit == "fahrenheit";
        var suffix = fahrenheit ? "°F" : "°C";

        Forecasts.Clear();

        if (forecasts.Count == 0)
        {
            if (generation != _refreshGeneration)
                return false;

            HasData = false;
            IsFahrenheit = fahrenheit;
            return true;
        }

        var today = forecasts[0];
        CurrentDateLabel = Loc.T("weather.today");
        CurrentDateSubtitle = today.DayName;
        CurrentTemp = $"{today.TempMax:0}{suffix}";
        CurrentTempMin = $"{today.TempMin:0}{suffix}";
        CurrentTempMaxValue = today.TempMax;
        CurrentTempMinValue = today.TempMin;
        CurrentConditionIcon = today.ConditionIcon;
        CurrentConditionLabel = today.ConditionLabel;
        CurrentWind = $"{today.WindSpeedMax:0} km/h";
        CurrentWindGusts = $"{today.WindGustsMax:0} km/h";
        CurrentWindArrowAngle = today.WindArrowAngle;
        HasCurrentPrecipitation = today.HasPrecipitation;
        CurrentPrecipitation = today.PrecipitationText;
        HasData = true;

        for (int i = 1; i < forecasts.Count; i++)
            Forecasts.Add(forecasts[i]);

        // Re-check after UI mutations: UpdateLocation may have bumped generation mid-apply.
        if (generation != _refreshGeneration)
            return false;

        // Flip unit last so MultiBindings see matching numbers + flag.
        IsFahrenheit = fahrenheit;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelRefresh();
        IsLoading = false;
    }
}
