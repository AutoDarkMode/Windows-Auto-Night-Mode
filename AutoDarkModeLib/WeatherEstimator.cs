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
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace AutoDarkModeLib;

/// <summary>
/// Estimates how much of the daylight of a clear sky the current weather lets through, used by the weather condition in the service and the app preview
/// </summary>
public static class WeatherEstimator
{
    // Open-Meteo updates its current weather every 15 minutes
    public const int MinimumIntervalMin = 15;
    // near the horizon the haze is multiplied by the long air path, so an ordinary hazy morning (10 km visibility) reads as gloom
    public const double MinimumSunHeightDeg = 15;
    // the theme returns to light this many percent above the dark threshold, so a sky hovering around it doesn't flip the theme
    public const int ThresholdHysteresisPercent = 10;

    // visibility of a clean atmosphere, beyond it the haze is not told apart
    private const double CleanVisibilityKm = 25;
    // the aerosols sit in roughly the lowest 1.2 km
    private const double AerosolDepthPerKmExtinction = 1.2;
    // fog and thick haze scatter the sunlight rather than absorb it, about a fifth of it still reaches the ground (an estimate)
    private const double MinimumHazeTransmission = 0.2;

    // the key and app id are the public ones of the Windows Weather app
    private const string BingWeatherUrl = "https://api.msn.com/weather/current?locale=en-US&lat={0}&lon={1}&units=C&appId=9e21380c-ff19-4c78-b4ea-19558e93a5d3&apiKey=OkWqHMuutahBXs3dBoygqCjgXRt6CV4i5V7SRQURrT&ocid=weather-app-win&wrapOData=false";

    private static readonly HttpClient WeatherClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly object WeatherLock = new();
    private static DateTime _lastRequest;
    private static (double Lat, double Lon, WeatherProvider Provider) _lastRequestKey;
    private static Task<double> _lastRequestTask;

    /// <summary>
    /// Returns the part of the clear sky daylight (0 to 1) the weather at the location lets through,
    /// or null while the sun is less than <see cref="MinimumSunHeightDeg"/> above the horizon.
    /// The provider is asked at most every <see cref="MinimumIntervalMin"/> minutes, failed requests included.
    /// </summary>
    public static async Task<double?> FetchDaylightAsync(double lat, double lon, WeatherProvider provider)
    {
        bool isValidLocation = Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180;
        if (!isValidLocation) throw new ArgumentOutOfRangeException(nameof(lat), $"invalid location {lat}, {lon}");
        if (!IsSunHighEnough(lat, lon, DateTime.UtcNow)) return null;

        Task<double> request;
        lock (WeatherLock)
        {
            bool isRecentRequestForLocation = _lastRequestKey == (lat, lon, provider) && DateTime.Now - _lastRequest < TimeSpan.FromMinutes(MinimumIntervalMin);
            if (!isRecentRequestForLocation)
            {
                _lastRequest = DateTime.Now;
                _lastRequestKey = (lat, lon, provider);
                _lastRequestTask = provider switch
                {
                    WeatherProvider.Bing => FetchBingDaylightAsync(lat, lon),
                    _ => FetchOpenMeteoDaylightAsync(lat, lon)
                };
            }
            // callers within the interval share the request, also while it is still running or after it failed
            request = _lastRequestTask;
        }
        return await request;
    }

    /// <summary>
    /// Whether the sun is high enough at the location for the weather to be judged
    /// </summary>
    public static bool IsSunHighEnough(double lat, double lon, DateTime utc)
    {
        return GetSunHeightRad(lat, lon, utc) * 180 / Math.PI >= MinimumSunHeightDeg;
    }

    // Open-Meteo reports the measured global radiation, compared against the radiation of a clear sky
    private static async Task<double> FetchOpenMeteoDaylightAsync(double lat, double lon)
    {
        string url = string.Format(CultureInfo.InvariantCulture, "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}&current=shortwave_radiation", lat, lon);
        string data = await WeatherClient.GetStringAsync(url);
        using JsonDocument json = JsonDocument.Parse(data);
        bool hasRadiation = json.RootElement.TryGetProperty("current", out JsonElement current)
            && current.ValueKind == JsonValueKind.Object
            && current.TryGetProperty("shortwave_radiation", out JsonElement radiation)
            && radiation.ValueKind == JsonValueKind.Number;
        if (!hasRadiation) throw new InvalidDataException("weather response has no solar radiation");

        // the radiation is the mean of the past 15 minutes, so the clear sky is taken in the middle of them
        double sunHeight = GetSunHeightRad(lat, lon, DateTime.UtcNow.AddMinutes(-7.5));
        double clearSky = GetClearSkyIrradiance(sunHeight);
        if (clearSky <= 0) return 1;
        return Math.Clamp(current.GetProperty("shortwave_radiation").GetDouble() / clearSky, 0, 1);
    }

    // Bing Weather reports no radiation, so the daylight is modelled from its sky, haze and UV readings
    private static async Task<double> FetchBingDaylightAsync(double lat, double lon)
    {
        string url = string.Format(CultureInfo.InvariantCulture, BingWeatherUrl, lat, lon);
        string data = await WeatherClient.GetStringAsync(url);
        using JsonDocument json = JsonDocument.Parse(data);
        JsonElement current = json.RootElement.GetProperty("responses")[0].GetProperty("weather")[0].GetProperty("current");
        bool hasCloudCover = current.TryGetProperty("cloudCover", out JsonElement cloudCover) && cloudCover.ValueKind == JsonValueKind.Number;
        if (!hasCloudCover) throw new InvalidDataException("weather response has no cloud cover");

        double? visibilityKm = TryGetNumber(current, "vis");
        double? uvIndex = TryGetNumber(current, "uv");
        string weatherCode = current.TryGetProperty("wx", out JsonElement wx) && wx.ValueKind == JsonValueKind.String ? wx.GetString() : null;
        double sunHeight = GetSunHeightRad(lat, lon, DateTime.UtcNow);
        return EstimateDaylight(sunHeight, cloudCover.GetDouble() / 100, visibilityKm, uvIndex, weatherCode);
    }

    private static double? TryGetNumber(JsonElement element, string name)
    {
        bool hasNumber = element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number;
        return hasNumber ? value.GetDouble() : null;
    }

    /// <summary>
    /// Models the part of the clear sky daylight (0 to 1) that reaches the ground.
    /// Haze: the extinction of the visibility (Koschmieder) beyond a clean atmosphere weakens the sunshine.
    /// Clouds: Kasten and Czeplak, G = Gclear * (1 - 0.75 * N^3.4), blended with the cloudiness the UV index implies once the sun is high enough to read it.
    /// Precipitation: rain and storm clouds pass less light than the average cloud of their cover, so they cap the cloud transmission, the more the cloud cover is closed the fuller.
    /// </summary>
    public static double EstimateDaylight(double sunHeightRad, double cloudFraction, double? visibilityKm, double? uvIndex, string weatherCode)
    {
        double sinHeight = Math.Sin(sunHeightRad);
        if (sinHeight <= 0) return 0;

        double clouds = Math.Clamp(cloudFraction, 0, 1);
        double cloudTransmission = 1 - 0.75 * Math.Pow(clouds, 3.4);

        // UV index of a clear sky: 12.5 * cos(zenith)^2.42, Bing rounds it, so it is only trusted when the clear sky value is not small
        double clearSkyUv = 12.5 * Math.Pow(sinHeight, 2.42);
        bool isUvReadable = uvIndex.HasValue && clearSkyUv >= 2.5;
        if (isUvReadable)
        {
            cloudTransmission = 0.5 * cloudTransmission + 0.5 * Math.Clamp(uvIndex.Value / clearSkyUv, 0, 1);
        }
        // the cap holds under an overcast sky, a mostly open sky only weakens it in proportion to the cover
        double precipitationCap = 1 - (1 - GetPrecipitationCap(weatherCode)) * clouds;
        cloudTransmission = Math.Min(cloudTransmission, precipitationCap);

        // aerosol optical depth is about the extinction coefficient times the aerosol layer height, the global radiation only loses about half of what the direct beam loses
        double airMass = 1 / (sinHeight + 0.50572 * Math.Pow(6.07995 + sunHeightRad * 180 / Math.PI, -1.6364));
        double extraDepth = Math.Max(0, AerosolDepthPerKmExtinction * (3.912 / Math.Clamp(visibilityKm ?? CleanVisibilityKm, 0.05, CleanVisibilityKm) - 3.912 / CleanVisibilityKm));
        double hazeTransmission = Math.Max(MinimumHazeTransmission, Math.Exp(-0.5 * extraDepth * airMass));

        return hazeTransmission * cloudTransmission;
    }

    // the cloud cover only tells how much sky is covered, a shower overhead blocks the sun even at a broken cover.
    // Overcast transmission by cloud type (Kasten and Czeplak 1980): stratocumulus 0.25, stratus 0.18, nimbostratus 0.16, storm clouds less than 0.1
    private static double GetPrecipitationCap(string weatherCode)
    {
        if (string.IsNullOrEmpty(weatherCode)) return 1;
        return weatherCode switch
        {
            _ when weatherCode.Contains("TS") => 0.08,
            _ when weatherCode.StartsWith('+') => 0.16,
            _ when weatherCode.StartsWith('-') || weatherCode.Contains("SH") || weatherCode.Contains("DZ") => 0.25,
            _ when weatherCode.Contains("RA") || weatherCode.Contains("SN") => 0.18,
            _ => 1
        };
    }

    // Haurwitz global irradiance of a clear sky in W/m^2, which already includes the air mass
    private static double GetClearSkyIrradiance(double sunHeightRad)
    {
        double sinHeight = Math.Sin(sunHeightRad);
        return sinHeight > 0 ? 1098 * sinHeight * Math.Exp(-0.059 / sinHeight) : 0;
    }

    /// <summary>
    /// Returns the height of the sun above the horizon in radians (approximate solar position algorithm)
    /// </summary>
    public static double GetSunHeightRad(double lat, double lon, DateTime utc)
    {
        double dayOfYear = utc.DayOfYear + (utc.Hour + utc.Minute / 60.0) / 24;
        double gamma = 2 * Math.PI / 365 * (dayOfYear - 1);
        double declination = 0.006918 - 0.399912 * Math.Cos(gamma) + 0.070257 * Math.Sin(gamma)
            - 0.006758 * Math.Cos(2 * gamma) + 0.000907 * Math.Sin(2 * gamma);
        double equationOfTimeMin = 229.18 * (0.000075 + 0.001868 * Math.Cos(gamma) - 0.032077 * Math.Sin(gamma)
            - 0.014615 * Math.Cos(2 * gamma) - 0.040849 * Math.Sin(2 * gamma));
        double solarTimeMin = utc.Hour * 60 + utc.Minute + utc.Second / 60.0 + equationOfTimeMin + 4 * lon;
        double hourAngle = (solarTimeMin / 4 - 180) * Math.PI / 180;
        double latRad = lat * Math.PI / 180;
        double sinHeight = Math.Sin(latRad) * Math.Sin(declination) + Math.Cos(latRad) * Math.Cos(declination) * Math.Cos(hourAngle);
        return Math.Asin(Math.Clamp(sinHeight, -1, 1));
    }
}
