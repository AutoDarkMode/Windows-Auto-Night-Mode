#region copyright
//  Copyright (C) 2022 Auto Dark Mode
//
//  This program is free software: you can redistribute it and/or modify
//  it under the terms of the GNU General Public License as published by
//  the Free Software Foundation, either version 3 of the License, or
//  (at your option) any later version.
//
//  This program is distributed in the hope that it will be useful,
//  but WITHOUT ANY WARRANTY; without even the implied warranty of
//  MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
//  GNU General Public License for more details.
//
//  You should have received a copy of the GNU General Public License
//  along with this program.  If not, see <https://www.gnu.org/licenses/>.
#endregion
using System;
using System.Threading.Tasks;
using AutoDarkModeLib;
using AutoDarkModeSvc.Core;
using AutoDarkModeSvc.Timers;

namespace AutoDarkModeSvc.Modules;

/// <summary>
/// Requests the dark theme during the day while the weather blocks most of the daylight, like dark theme on battery
/// </summary>
public class WeatherModule : AutoDarkModeModule
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
    public override string TimerAffinity => TimerName.Main;
    private GlobalState State { get; } = GlobalState.Instance();
    private AdmConfigBuilder builder { get; } = AdmConfigBuilder.Instance();
    private DateTime _lastSample;
    private (double Lat, double Lon, WeatherProvider Provider) _lastSampleKey;

    public WeatherModule(string name, bool fireOnRegistration) : base(name, fireOnRegistration) { }

    public override async Task Fire(object caller = null)
    {
        // the startup switch applies the theme first, the condition joins on the next tick
        if (!State.InitSyncSwitchPerformed) return;

        if (builder.LocationData.LastUpdate == default)
        {
            Logger.Debug("no location available for the weather condition");
            return;
        }
        double lat = builder.LocationData.Lat;
        double lon = builder.LocationData.Lon;
        DateTime utc = DateTime.UtcNow;

        State.Weather.IsDaytime = WeatherEstimator.GetSunHeightRad(lat, lon, utc) > 0;
        if (!State.Weather.IsDaytime)
        {
            State.Weather.Daylight = null;
            SetGloomy(false);
            return;
        }

        // the sky is too dim near the horizon to tell the weather apart, so the last reading is kept until the sun is high enough
        var sampleKey = (lat, lon, builder.Config.Weather.Provider);
        TimeSpan interval = TimeSpan.FromMinutes(Math.Max(WeatherEstimator.MinimumIntervalMin, builder.Config.Weather.IntervalMin));
        bool isSampleDue = DateTime.Now - _lastSample >= interval || sampleKey != _lastSampleKey;
        if (isSampleDue && WeatherEstimator.IsSunHighEnough(lat, lon, utc))
        {
            _lastSample = DateTime.Now;
            _lastSampleKey = sampleKey;
            try
            {
                State.Weather.Daylight = await WeatherEstimator.FetchDaylightAsync(lat, lon, sampleKey.Provider);
                Logger.Debug($"weather lets through {State.Weather.Daylight:P0} of the clear sky daylight");
            }
            catch (Exception ex)
            {
                Logger.Warn("could not get the weather: {0}", ex.Message);
            }
        }

        // evaluated on every tick, so a changed threshold applies without asking the weather again
        if (State.Weather.Daylight is double daylight)
        {
            int thresholdPercent = builder.Config.Weather.DarkThreshold + (State.Weather.IsGloomy ? WeatherEstimator.ThresholdHysteresisPercent : 0);
            SetGloomy(daylight * 100 < thresholdPercent);
        }
    }

    private void SetGloomy(bool isGloomy)
    {
        if (State.Weather.IsGloomy == isGloomy) return;
        State.Weather.IsGloomy = isGloomy;
        Logger.Info(isGloomy
            ? $"weather is gloomy ({State.Weather.Daylight:P0} of the clear sky daylight), requesting dark theme"
            : "weather condition ended, resolving theme");
        ThemeManager.RequestSwitch(new(SwitchSource.WeatherModule));
    }

    public override void DisableHook()
    {
        base.DisableHook();
        State.Weather.Daylight = null;
        State.Weather.IsDaytime = false;
        SetGloomy(false);
    }
}
