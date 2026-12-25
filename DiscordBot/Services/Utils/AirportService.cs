using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using DiscordBot.Settings;
using DiscordBot.Utils;
using Newtonsoft.Json;

namespace DiscordBot.Services.Utils;

public class AirportService
{
    private readonly WeatherService _weatherService;
    private readonly ulong _botCommandsId;
    private readonly ulong _generalId;

    #region Amadeus

    private readonly string _flightApiKey;
    private readonly string _flightSecret;
    private DateTime _amadeusTokenExpiration = DateTime.Now;
    private string _amadeusToken = string.Empty;

    private const string BaseRoute = "https://test.api.amadeus.com/v2/";
    private const string FindCheapestRoute = "shopping/flight-offers";

    private const string CheapestRouteParam = "?originLocationCode={0}&destinationLocationCode={1}&departureDate={2}&adults=1&nonStop=false&max=5&currencyCode=USD";

    #region Return Results

    public class AmadeusRoot
    {
        public List<FlightInfo> data { get; set; } = [];
    }

    public class FlightInfo
    {
        public string type { get; set; } = string.Empty;
        public string id { get; set; } = string.Empty;
        public string source { get; set; } = string.Empty;
        public bool instantTicketingRequired { get; set; }
        public bool nonHomogeneous { get; set; }
        public bool oneWay { get; set; }
        public string lastTicketingDate { get; set; } = string.Empty;
        public int numberOfBookableSeats { get; set; }
        public List<Itinerary> itineraries { get; set; } = [];
        public Price price { get; set; } = null!;
        public PricingOptions pricingOptions { get; set; } = null!;
        public List<string> validatingAirlineCodes { get; set; } = [];
        // public List<TravelerPricing> travelerPricings { get; set; }
    }

    public class PricingOptions
    {
        public List<string> fareType { get; set; } = [];
        public bool includedCheckedBagsOnly { get; set; }
    }

    public class Price
    {
        public string currency { get; set; } = string.Empty;
        public string total { get; set; } = string.Empty;
        public string @base { get; set; } = string.Empty;
        public List<Fee> fees { get; set; } = [];
        public string grandTotal { get; set; } = string.Empty;

        public double GrandTotalNumber()
        {
            return double.TryParse(grandTotal, out double result) ? result : double.MinValue;
        }
    }

    public class Fee
    {
        public string amount { get; set; } = string.Empty;
        public string type { get; set; } = string.Empty;
    }

    public class Itinerary
    {
        public string duration { get; set; } = string.Empty;
        public List<Segment> segments { get; set; } = [];
    }

    public class Segment
    {
        public FlightDetails departure { get; set; } = null!;
        public FlightDetails arrival { get; set; } = null!;
        public string carrierCode { get; set; } = string.Empty;
        public string number { get; set; } = string.Empty;
        // public Aircraft aircraft { get; set; }
        // public Operating operating { get; set; }
        public string duration { get; set; } = string.Empty;
        public string id { get; set; } = string.Empty;
        public int numberOfStops { get; set; }
        public bool blacklistedInEU { get; set; }
    }

    public class FlightDetails
    {
        public string iataCode { get; set; } = string.Empty;
        public DateTime at { get; set; }
    }

    public class AmadeusAuthRoot
    {
        public string type { get; set; } = string.Empty;
        public string username { get; set; } = string.Empty;
        public string application_name { get; set; } = string.Empty;
        public string client_id { get; set; } = string.Empty;
        public string token_type { get; set; } = string.Empty;
        public string access_token { get; set; } = string.Empty;
        public int expires_in { get; set; }
        public string state { get; set; } = string.Empty;
        public string scope { get; set; } = string.Empty;
    }

    #endregion // Return Results

    #endregion // Amadeus

    #region AirLabs

    private string _airLabsNearbyCityRoute =
        "https://airlabs.co/api/v9/nearby?lat={0}&lng={1}&distance=100";
    private string _airLabsAPIInclude = "&api_key={0}";
    private string _airLabsAPIRequiredFields = "&_fields=iata_code";

    #region Return Results

    public class AirLabsAirport
    {
        public string icao_code { get; set; } = string.Empty;
        public string country_code { get; set; } = string.Empty;
        public string iata_code { get; set; } = string.Empty;
        public double lng { get; set; }
        public string city { get; set; } = string.Empty;
        public string timezone { get; set; } = string.Empty;
        public string name { get; set; } = string.Empty;
        public string city_code { get; set; } = string.Empty;
        public string slug { get; set; } = string.Empty;
        public double lat { get; set; }
        public int popularity { get; set; }
        public double distance { get; set; }
    }

    public class AirLabsCity
    {
        public string country_code { get; set; } = string.Empty;
        public double lng { get; set; }
        public string timezone { get; set; } = string.Empty;
        public string name { get; set; } = string.Empty;
        public string city_code { get; set; } = string.Empty;
        public string slug { get; set; } = string.Empty;
        public double lat { get; set; }
        public int popularity { get; set; }
        public double distance { get; set; }
    }

    public class AirLabsRoot
    {
        public List<AirLabsAirport> airports { get; set; } = [];
        public List<AirLabsCity> cities { get; set; } = [];
    }

    public class AirLabsSuperRoot
    {
        public AirLabsRoot response { get; set; } = null!;
    }

    #endregion // Return Results

    #endregion // AirLabs

    public AirportService(BotSettings botSettings, WeatherService weatherService)
    {
        _weatherService = weatherService;
        _botCommandsId = botSettings.Channels.BotCommands.Id;
        _generalId = botSettings.Channels.General.Id;
        _flightApiKey = botSettings.ApiKeys.Flight;
        _flightSecret = botSettings.ApiKeys.FlightSecret;

        _airLabsAPIInclude = string.Format(_airLabsAPIInclude, botSettings.ApiKeys.AirLab);
        _airLabsNearbyCityRoute += _airLabsAPIInclude + _airLabsAPIRequiredFields;
    }

    #region Flight search

    /// <summary>What to tell someone who asks for flights in another channel than Bot-Commands or OffTopic, or null.</summary>
    public string? ChannelRefusal(ulong channelId) => channelId != _botCommandsId && channelId != _generalId
        ? $"Command can only be used in <#{_botCommandsId}> or <#{_generalId}>."
        : null;

    /// <summary>
    /// Looks for a flight between two cities, showing the progress and the result through <paramref name="show"/>.
    /// Returns null when a flight was found, else how long to leave the failure up.
    /// </summary>
    public async Task<TimeSpan?> FindFlightAsync(string from, string to, Func<Embed, Task> show)
    {
        EmbedBuilder embed = new();
        embed.Title = "Flight Finder";

        embed.Description = "Finding cities";
        await show(embed.Build());

        // Use Weather API to get lon/lat of cities
        var fromCity = await _weatherService.GetWeather(from);
        if (fromCity == null)
            return await NotFound($"{from} could not be found.");
        var toCity = await _weatherService.GetWeather(to);
        if (toCity == null)
            return await NotFound($"{to} could not be found.");

        // Find closest Airport using AirLabs API
        embed.Description = "Finding airports";
        await show(embed.Build());

        var fromAirport = await GetClosestAirport(fromCity.coord.Lat, fromCity.coord.Lon);
        if (fromAirport == null)
            return await NotFound($"Airport near {fromCity.name} ({fromCity.sys.country}) could not be found.");
        var toAirport = await GetClosestAirport(toCity.coord.Lat, toCity.coord.Lon);
        if (toAirport == null)
            return await NotFound($"Airport near {toCity.name} ({toCity.sys.country}) could not be found.");

        // Find cheapest flight using GetFlightInfo
        embed.Description = $"Searching {fromAirport.name} to {toAirport.name}";
        await show(embed.Build());

        var flights = await GetFlightInfo(fromAirport.iata_code, toAirport.iata_code, DaysUntilTuesday(DateTime.Now.DayOfWeek));
        if (flights == null || flights.Count == 0)
        {
            embed.Description += "\nNo flights found, sorry.";
            await show(embed.Build());
            return TimeSpan.FromSeconds(30);
        }

        var flight = flights[0];

        var itinerary = flight.itineraries.First();
        var numberOfStops = itinerary.segments.Count - 1;
        var departTime = itinerary.segments.First().departure;
        var arriveTime = itinerary.segments.Last().arrival;

        var totalDuration = itinerary.duration.Replace("PT", string.Empty);

        embed.Title += $" - {fromAirport.iata_code} to {toAirport.iata_code} | {flight.price.total} {flight.price.currency}";
        embed.ThumbnailUrl = $"https://countryflagsapi.com/png/{toAirport.country_code}";
        embed.Description = $"{fromAirport.name} to {toAirport.name}";
        embed.Description += $"\nDuration: {totalDuration}, with {(numberOfStops > 1 ? "at least" : string.Empty)} {numberOfStops} stop{(numberOfStops != 1 ? "s" : string.Empty)}.";
        // embed.Description +=
        //     $"\nSeats remaining: {flight.numberOfBookableSeats}, Bags: {(flight.pricingOptions.includedCheckedBagsOnly ? "Y" : "N")}, OneWay: {(flight.oneWay ? "Y" : "N")}";
        embed.Description += $"\nDepart: {FlightTime(departTime.at)}, Arrive: {FlightTime(arriveTime.at)}";

        // string price = $"Base: {flight.price.@base}";
        // foreach (var fee in flight.price.fees)
        // {
        //     if (float.Parse(fee.amount) > 0)
        //     {
        //         price += $"\n{fee.type}: {fee.amount}";
        //     }
        // }
        // embed.AddField($"Total Price ({flight.price.grandTotal} {flight.price.currency})", price);

        await show(embed.Build());
        return null;

        async Task<TimeSpan?> NotFound(string reason)
        {
            embed.Description += $"\n{reason}";
            await show(embed.Build());
            return TimeSpan.FromSeconds(10);
        }
    }

    /// <summary>How many days from <paramref name="today"/> to the Tuesday flights are searched for: 0 on a Tuesday.</summary>
    internal static int DaysUntilTuesday(DayOfWeek today) => (DayOfWeek.Tuesday - today + 7) % 7;

    internal static string FlightTime(DateTime at) => at.ToString("dd/MM/yy HH:mm", CultureInfo.InvariantCulture);

    #endregion // Flight search

    public async Task<AirLabsAirport?> GetClosestAirport(double lat, double lng)
    {
        var url = string.Format(_airLabsNearbyCityRoute, lat, lng);

        var result = await SerializeUtil.LoadUrlDeserializeResult<AirLabsSuperRoot>(url);
        if (result?.response?.airports == null)
            return null;

        // Sort by popularity
        result.response.airports.Sort((a, b) => b.popularity.CompareTo(a.popularity));
        // Return first Airport that has a IATA code
        return result.response.airports.FirstOrDefault(a => !string.IsNullOrEmpty(a.iata_code));
    }

    #region Utility Methods

    public async Task<bool> GetValidationToken()
    {
        if (_amadeusTokenExpiration > DateTime.Now)
            return true;

        var url = "https://test.api.amadeus.com/v1/security/oauth2/token";
        var data = "grant_type=client_credentials&client_id=" + _flightApiKey + "&client_secret=" + _flightSecret;

        HttpClient client = new();
        var response = await client.PostAsync(url, new StringContent(data, Encoding.UTF8, "application/x-www-form-urlencoded"));

        if (!response.IsSuccessStatusCode) return false;

        var result = await response.Content.ReadAsStringAsync();
        var authRoot = JsonConvert.DeserializeObject<AmadeusAuthRoot>(result);
        if (authRoot == null) return false;

        _amadeusToken = authRoot.access_token;
        _amadeusTokenExpiration = DateTime.Now.AddSeconds(authRoot.expires_in - 1);
        return true;
    }

    public async Task<List<FlightInfo>?> GetFlightInfo(string from, string to, int daysFromNow = 2)
    {
        if (!await GetValidationToken())
            return null;

        var url = BaseRoute + FindCheapestRoute + string.Format(CheapestRouteParam, from, to, DateTime.Now.AddDays(daysFromNow).ToString("yyyy-MM-dd"));

        HttpClient client = new();
        HttpRequestHeaders headers = client.DefaultRequestHeaders;
        headers.Add("Authorization", "Bearer " + _amadeusToken);

        var response = await client.GetAsync(url);
        if (!response.IsSuccessStatusCode) return null;

        var result = await response.Content.ReadAsStringAsync();
        var root = JsonConvert.DeserializeObject<AmadeusRoot>(result);
        if (root == null) return null;

        root.data.Sort((a, b) => b.price.GrandTotalNumber().CompareTo(a.price.GrandTotalNumber()));
        return root.data;
    }

    #endregion // Utility Methods
}