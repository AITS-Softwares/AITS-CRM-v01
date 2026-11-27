using Microsoft.AspNetCore.Mvc;
using System.Text.Json;

namespace Erp_Aits.Controllers
{
    public class LocationController : Controller
    {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<LocationController> _logger;

        public LocationController(IHttpClientFactory httpClientFactory, ILogger<LocationController> logger)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        [HttpGet]
        public async Task<IActionResult> Reverse(double latitude, double longitude)
        {
            if (latitude is < -90 or > 90 || longitude is < -180 or > 180)
                return Json(new { success = false, message = "Invalid coordinates." });

            try
            {
                var client = _httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(12);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("ConversIQ-CRM/1.0");
                client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
                var url = $"https://nominatim.openstreetmap.org/reverse?format=jsonv2&addressdetails=1&zoom=18&accept-language=en&lat={latitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}&lon={longitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
                using var response = await client.GetAsync(url);
                response.EnsureSuccessStatusCode();
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var root = document.RootElement;
                var address = root.TryGetProperty("address", out var addressElement) ? addressElement : default;

                string Pick(params string[] names)
                {
                    if (address.ValueKind != JsonValueKind.Object) return string.Empty;
                    foreach (var name in names)
                        if (address.TryGetProperty(name, out var value) && !string.IsNullOrWhiteSpace(value.GetString()))
                            return value.GetString()!;
                    return string.Empty;
                }

                var area = Pick("neighbourhood", "suburb", "city_district", "borough", "quarter", "residential", "road", "hamlet", "village");
                var city = Pick("city", "town", "municipality", "village");

                // Rural addresses often do not contain a neighbourhood/suburb. In that
                // case Nominatim supplies the taluka/district as the most useful area.
                if (string.IsNullOrWhiteSpace(area) || string.Equals(area, city, StringComparison.OrdinalIgnoreCase))
                    area = Pick("county", "state_district", "state");
                if (string.IsNullOrWhiteSpace(city))
                    city = Pick("county", "state_district", "state");
                var parts = new[] { area, city }.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var display = string.Join(", ", parts);
                if (string.IsNullOrWhiteSpace(display) && root.TryGetProperty("display_name", out var displayName)) display = displayName.GetString() ?? string.Empty;
                return Json(new { success = true, area, city, display });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Unable to reverse geocode {Latitude}, {Longitude}", latitude, longitude);
                return Json(new { success = false, message = "Area and city could not be resolved." });
            }
        }
    }
}
