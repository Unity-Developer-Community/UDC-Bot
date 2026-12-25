using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.IO;
using System.Net;
using System.Net.Http;
using Discord;
using Discord.WebSocket;
using DiscordBot.Settings;
using Newtonsoft.Json;

namespace DiscordBot.Services.Code.Tips;

/// <summary>The messages of a tip list, or why there are none.</summary>
public sealed record TipListing(string? Refusal, IReadOnlyList<(string? Text, Embed? Embed)> Pages);

public class TipService
{
    private const string ServiceName = "TipService";
    private const string DatabaseName = "tips.json";
    // Discord's limit.
    private const int MaxFilesPerMessage = 10;

    private readonly BotSettings _settings;
    private readonly ILoggingService _loggingService;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly string _imageDirectory = null!;

    private ConcurrentDictionary<string, List<Tip>> _tips = new();
    private bool _isRunning = false;
    private bool _readOnly = false;

    private Regex? keywordPattern = null;

    public TipService(BotSettings settings, ILoggingService loggingService, IHttpClientFactory httpClientFactory)
    {
        _settings = settings;
        _loggingService = loggingService;
        _httpClientFactory = httpClientFactory;

        if (string.IsNullOrEmpty(_settings.ServerRootPath))
        {
            _loggingService.LogAction($"[{ServiceName}] Off: ServerRootPath is not set.", ExtendedLogSeverity.Warning);
            _isRunning = false;
            return;
        }

        if (string.IsNullOrEmpty(_settings.UnityHelp.TipImageDirectory))
        {
            _loggingService.LogAction($"[{ServiceName}] Off: UnityHelp.TipImageDirectory is not set.", ExtendedLogSeverity.Warning);
            _isRunning = false;
            return;
        }

        _imageDirectory = Path.Combine(_settings.ServerRootPath, _settings.UnityHelp.TipImageDirectory);

        Initialize();
    }

    private void Initialize()
    {
        if (_isRunning) return;

        _readOnly = false;
        var jsonPath = GetTipPath(DatabaseName); ;
        if (!Directory.Exists(_imageDirectory))
        {
            _loggingService.LogAction($"[{ServiceName}] Created the empty tip directory {_imageDirectory}.", ExtendedLogSeverity.Info);
            Directory.CreateDirectory(_imageDirectory);
            File.WriteAllText(jsonPath, "{}");
        }
        else
        {
            var files = new DirectoryInfo(_imageDirectory).EnumerateFiles("*.*", SearchOption.AllDirectories).ToList();
            var directorySize = files.Sum(file => file.Length);
            _readOnly = directorySize > _settings.UnityHelp.TipMaxDirectoryFileSize;
            _loggingService.LogAction($"[{ServiceName}] {DirectorySummary(files.Count, directorySize, _settings.UnityHelp.TipMaxDirectoryFileSize)}",
                _readOnly ? ExtendedLogSeverity.Warning : ExtendedLogSeverity.Info);
            var blocking = ReloadTipDatabase();
        }

        _isRunning = true;
    }

    /// <summary><c>12 tip files, 3.4 MB of 1024 MB.</c>, or a warning that the limit is reached.</summary>
    internal static string DirectorySummary(int fileCount, long bytes, long limitBytes)
    {
        var files = $"{fileCount} tip file{(fileCount == 1 ? "" : "s")}";
        return bytes > limitBytes
            ? $"{files}, {Megabytes(bytes)}, over the {Megabytes(limitBytes)} limit: no new tips can be added this session."
            : $"{files}, {Megabytes(bytes)} of {Megabytes(limitBytes)}.";
    }

    private static string Megabytes(long bytes) => $"{bytes / 1024f / 1024f:0.#} MB";

    private bool IsValidTipKeyword(string keyword)
    {
        // Start with ascii letter
        // continue with ascii letters, digits, limited punctuation
        // no whitespace, no commas
        //
        // valid examples:  "dr.mendeleev" "f451" "wash_hands" "Poe's-Law"
        //
        if (keywordPattern == null)
            keywordPattern = new Regex(@"^[a-z][a-z.0-9_'-]*$", RegexOptions.IgnoreCase);

        if (!keywordPattern.IsMatch(keyword))
            return false;

        return true;
    }

    private bool IsValidTipAttachment(IAttachment attachment)
    {
        if (attachment.Size > _settings.UnityHelp.TipMaxImageFileSize)
            return false;

        // Discord-friendly attachment image file formats only
        //
        if (attachment.Filename.EndsWith(".png")) return true;
        if (attachment.Filename.EndsWith(".webp")) return true;
        if (attachment.Filename.EndsWith(".jpg")) return true;

        return false;
    }

    public string GetTipPath(string filename)
    {
        return Path.Combine(_imageDirectory, filename);
    }

    public async Task AddTip(IUserMessage message, string keywords, string content)
    {
        if (_readOnly)
        {
            await message.Channel.SendMessageAsync("Cannot add or modify tips in the database at this time.");
            return;
        }

        if (string.IsNullOrEmpty(keywords))
        {
            await message.Channel.SendMessageAsync("No valid keywords given to store a new tip.");
            return;
        }

        var keywordList = keywords.Split(',')
            .Select(k => k.Trim())
            .Where(IsValidTipKeyword)
            .ToList();
        if (keywordList.Count == 0)
        {
            await message.Channel.SendMessageAsync("No valid keywords given to store a new tip.");
            return;
        }

        var imagePaths = new List<string>();
        foreach (var attachment in message.Attachments)
        {
            if (!IsValidTipAttachment(attachment))
                continue;

            var newFileName =
                Guid.NewGuid().ToString() +
                attachment.Filename.Substring(attachment.Filename.LastIndexOf('.'));
            var filePath = GetTipPath(newFileName);

            using var client = _httpClientFactory.CreateClient();
            await using var stream = await client.GetStreamAsync(attachment.Url);
            await using var file = File.Create(filePath);
            await stream.CopyToAsync(file);

            imagePaths.Add(newFileName);
        }

        // Need content and/or a valid attachment
        if (imagePaths.Count == 0 && string.IsNullOrEmpty(content))
        {
            await message.Channel.SendMessageAsync("No valid content given to store a new tip.");
            return;
        }

        ulong id = message.Id;
        var tip = new Tip
        {
            Id = id,
            Content = content,
            Keywords = keywordList,
            ImagePaths = imagePaths
        };

        foreach (var keyword in keywordList)
        {
            _tips.AddOrUpdate(keyword, new List<Tip> { tip }, (key, list) =>
            {
                list.Add(tip);
                return list;
            });
        }

        await CommitTipDatabase();

        string words = string.Join("`, `", keywordList);
        await _loggingService.LogAction(
            $"[{ServiceName}] Added tip {id} from {message.Author.Username} with {keywordList.Count} keywords.",
            ExtendedLogSeverity.Info);

        // Send a confirmation message
        if (message.Channel is SocketTextChannel textChannel)
        {
            var builder = new EmbedBuilder()
                .WithTitle("Tip Added")
                .WithDescription($"Your tip has been added with the keywords `{words}` and ID {tip.Id}.")
                .WithColor(Color.Green);

            // TODO: (James) Attach the images if they exist?

            await textChannel.SendMessageAsync(embed: builder.Build());
        }
    }

    public async Task RemoveTip(IUserMessage message, Tip tip)
    {
        if (tip == null)
        {
            await message.Channel.SendMessageAsync("No such tip found to be removed.");
            return;
        }

        foreach (string keyword in tip.Keywords)
        {
            if (!_tips.ContainsKey(keyword))
                continue;
            _tips[keyword].RemoveAll(t => t.Id == tip.Id);
            if (_tips[keyword].Count == 0)
                _tips.Remove(keyword, out _);
        }

        foreach (string imagePath in tip.ImagePaths)
        {
            try
            {
                File.Delete(GetTipPath(imagePath));
            }
            catch (Exception e)
            {
                await _loggingService.LogAction(
                    $"[{ServiceName}] Failed to remove tip image: {e}", ExtendedLogSeverity.Warning);
            }
        }

        await CommitTipDatabase();

        string keywords = string.Join("`, `", tip.Keywords);
        await message.Channel.SendMessageAsync($"Removed a tip with keywords `{keywords}`.", allowedMentions: AllowedMentions.None);
    }

    public async Task ReplaceTip(IUserMessage message, Tip tip, string content)
    {
        if (_readOnly)
        {
            await message.Channel.SendMessageAsync("Cannot add or modify tips in the database at this time.");
            return;
        }

        if (tip == null)
        {
            await message.Channel.SendMessageAsync("No such tip found to be replaced.");
            return;
        }

        await RemoveTip(message, tip);
        await AddTip(message, string.Join(",", tip.Keywords), content);
        // REVIEW: causes two CommitTipDatabase calls
    }

    public async Task ReloadTipDatabase()
    {
        var jsonPath = GetTipPath(DatabaseName); ;
        if (File.Exists(jsonPath))
        {
            var json = File.ReadAllText(jsonPath);
            _tips = JsonConvert.DeserializeObject<ConcurrentDictionary<string, List<Tip>>>(json)!;
            _ = _loggingService.LogAction(
                $"[{ServiceName}] Tip index has {_tips.Count} keywords.",
                ExtendedLogSeverity.Info);
        }

        //NOTE: elements of type Tip are not de-duplicated after loading in earlier versions
        // probably some Linq clever way of de-duplicating
        bool touched = false;
        var tips = new Dictionary<ulong, Tip>();
        foreach (string keyword in _tips.Keys)
        {
            var list = _tips[keyword];
            for (int i = 0; i < list.Count; i++)
            {
                ulong id = list[i].Id;
                if (tips.TryGetValue(id, out var tip))
                {
                    if (!Object.ReferenceEquals(list[i], tip))
                    {
                        list[i] = tip;
                        touched = true;
                    }
                }
                else
                {
                    tips[id] = list[i];
                }
            }
        }

        if (touched)
        {
            _ = _loggingService.LogAction(
                $"[{ServiceName}] Tip index was de-duplicated.",
                ExtendedLogSeverity.Info);
            await CommitTipDatabase();
        }
    }

    public async Task CommitTipDatabase()
    {
        // In same folder, we save json files
        var jsonPath = GetTipPath(DatabaseName);
        var settings = new JsonSerializerSettings
        {
            PreserveReferencesHandling = PreserveReferencesHandling.Objects
        };
        await File.WriteAllTextAsync(jsonPath,
            JsonConvert.SerializeObject(_tips,
                Formatting.Indented,
                settings));
    }

    public Tip? GetTip(ulong Id)
    {
        foreach (var kvp in _tips)
            foreach (var tip in kvp.Value)
                if (tip.Id == Id)
                    return tip;
        return null;
    }

    public List<Tip> GetAllTips()
    {
        var found = new List<Tip>();

        foreach (string keyword in _tips.Keys)
            foreach (Tip tip in _tips[keyword])
                if (found.All(t => t.Id != tip.Id))
                    found.Add(tip);

        return found;
    }

    public List<Tip> GetTips(string keywords)
    {
        var found = new List<Tip>();
        if (string.IsNullOrEmpty(keywords))
            return found;

        // TODO: if keywords looks numeric, get one tip based on id

        var keywordList = keywords.Split(',')
            .Select(k => k.Trim())
            .Where(IsValidTipKeyword)
            .ToList();

#if true
        // boolean AND search
        foreach (string keyword in keywordList)
            if (_tips.TryGetValue(keyword, out var tips))
                foreach (Tip tip in tips)
                    if (tip.Keywords.Intersect(keywordList).Count() == keywordList.Count)
                        if (found.All(t => t.Id != tip.Id))
                            found.Add(tip);
#else
        // boolean OR search
        foreach (string keyword in keywordList)
            if (_tips.TryGetValue(keyword, out var tips))
                foreach (Tip tip in tips)
                    if (found.All(t => t.Id != tip.Id))
                        found.Add(tip);
#endif

        return found;
    }

    /// <summary>Only moderators and tip helpers post and list tips.</summary>
    public bool CanUseTips(IUser user) =>
        user.HasRoleGroup(_settings.Roles.Moderator) || user.HasRoleGroup(_settings.Roles.TipsUser);

    /// <summary>
    /// The messages to post for these tips, counting a request for each. A message's embed is null when it only has images.
    /// </summary>
    public IReadOnlyList<(Embed? Card, List<FileAttachment> Files)> Reply(IReadOnlyList<Tip> tips)
    {
        var cards = TextCards(tips);
        var files = tips
            .Where(tip => tip.ImagePaths != null && tip.ImagePaths.Any())
            .SelectMany(tip => tip.ImagePaths)
            .Select(imagePath => new FileAttachment(GetTipPath(imagePath)))
            .Chunk(MaxFilesPerMessage)
            .ToList();

        var messages = Enumerable.Range(0, Math.Max(cards.Count, files.Count))
            .Select(i => (cards.ElementAtOrDefault(i), files.ElementAtOrDefault(i)?.ToList() ?? []))
            .ToList();

        // Counted last, so a reply that can't be built isn't a request.
        foreach (var tip in tips)
            tip.Requests++;

        return messages;
    }

    /// <summary>
    /// The text tips in order, each a field in a list. A tip too long for a field gets a card of its own, whose text can be
    /// as long as a message, and so as any tip. One card per message: Discord's length limit is for all cards in it.
    /// </summary>
    private static List<Embed?> TextCards(IReadOnlyList<Tip> tips)
    {
        var cards = new List<Embed?>();
        EmbedBuilder? list = null;

        // An image tip has no text, and Discord refuses a field without a value.
        foreach (var tip in tips.Where(tip => !string.IsNullOrWhiteSpace(tip.Content)))
        {
            var name = tip.Keywords.Count == 1 ? tip.Keywords[0] : "Multiple Keywords";
            if (tip.Content.Length > EmbedFieldBuilder.MaxFieldValueLength)
            {
                FinishList();
                cards.Add(new EmbedBuilder().WithTitle(name).WithDescription(tip.Content).Build());
                continue;
            }

            if (list != null && (list.Fields.Count == EmbedBuilder.MaxFieldCount
                                 || list.Length + name.Length + tip.Content.Length > EmbedBuilder.MaxEmbedLength))
                FinishList();
            list ??= new EmbedBuilder()
                .WithTitle("Tip List")
                .WithDescription("Here are the tips for your keywords:");
            list.AddField(name, tip.Content);
        }
        FinishList();
        return cards;

        void FinishList()
        {
            if (list != null)
                cards.Add(list.Build());
            list = null;
        }
    }

    /// <summary>The tips matching <paramref name="keywords"/>, or all of them when there are none.</summary>
    public TipListing List(string[] keywords) => keywords.Length > 0
        ? Listing(GetTips(string.Join(",", keywords)), searched: true)
        : Listing(GetAllTips().OrderBy(t => t.Id).ToList(), searched: false);

    /// <summary>
    /// A search shows fewer than 20 tips. Without one, 20 or more are too many to list, so their keywords are shown.
    /// </summary>
    internal static TipListing Listing(IReadOnlyList<Tip> tips, bool searched)
    {
        const int floodCount = 20;
        const int keywordsPerMessage = 150;
        var pages = new List<(string? Text, Embed? Embed)>();

        if (searched)
        {
            if (tips.Count == 0)
                return new TipListing("No tips for the keywords provided were found.", pages);
            if (tips.Count >= floodCount)
                return new TipListing($"Total of {tips.Count} tips found for the keywords provided; refine your search.", pages);
        }
        else if (tips.Count >= floodCount)
        {
            pages.Add(($"Total of {tips.Count} tips found, add one or more keywords to narrow the search.", null));
            var termList = tips.SelectMany(t => t.Keywords).Distinct().OrderBy(k => k).ToList();
            while (termList.Count > 0)
            {
                var count = termList.Count > keywordsPerMessage ? keywordsPerMessage - 10 : termList.Count;
                pages.Add(($"Keywords: {string.Join(", ", termList.Take(count).Select(term => $"`{term}`"))}", null));
                termList.RemoveRange(0, count);
            }
            return new TipListing(null, pages);
        }

        foreach (var chunk in tips.Chunk(10))
        {
            var builder = new EmbedBuilder();
            if (pages.Count == 0)
            {
                builder
                    .WithTitle("List of Tips")
                    .WithDescription("Tips available for the following keywords:");
            }

            foreach (var tip in chunk)
            {
                var keywordlist = string.Join("`, `", tip.Keywords.OrderBy(k => k));
                var images = string.Concat(Enumerable.Repeat(" :frame_photo:", tip.ImagePaths.Count));
                builder.AddField($"ID: {tip.Id} {images}", $"`{keywordlist}`");
            }

            pages.Add((null, builder.Build()));
        }

        return new TipListing(null, pages);
    }
}
