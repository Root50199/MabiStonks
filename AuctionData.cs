using System.IO;
using System.Globalization;
using System.Net.Http;
using System.ComponentModel;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TuanTimer;

internal sealed record CatalogPlayer(
    [property: System.Text.Json.Serialization.JsonPropertyName("id")] string? Id,
    [property: System.Text.Json.Serialization.JsonPropertyName("name")] string? Name,
    [property: System.Text.Json.Serialization.JsonPropertyName("tts_phonetics")] string? Phonetics);

internal static class LocalClock
{
    public static string Display(DateTimeOffset value) =>
        value.ToLocalTime().ToString("MM/dd/yy h:mm:ss tt", CultureInfo.InvariantCulture);
}

internal sealed class Settings
{
    public string ApiUrl { get; set; } = "http://127.0.0.1:18317";
    public List<string> SidebarOrder { get; set; } = [];

    internal List<string> MoveCharacter(IEnumerable<string> visible, string source, string target)
    {
        var rows = visible.Where(id => id.Length > 0).Distinct().ToList();
        int from = rows.IndexOf(source), to = rows.IndexOf(target);
        if (from < 0 || to < 0 || from == to) return SidebarOrder;
        var shown = rows.ToHashSet();
        var order = (SidebarOrder ?? []).Concat(rows).Distinct().ToList();
        rows.RemoveAt(from);
        rows.Insert(to, source);
        int index = 0;
        return order.Select(id => shown.Contains(id) ? rows[index++] : id).ToList();
    }

    public HashSet<string> Tracked { get; set; } = [];
    public Dictionary<string, string> CharacterNames { get; set; } = [];
    public bool Initialized { get; set; }
    public string ExpiryAlert { get; set; } = "Speech";
    public bool ItemExpiryAlert { get; set; } = true;
    public string NotificationAlert { get; set; } = "Speech";
    public string FynnAlert { get; set; } = "Sound";

    internal void InstallFynnSound(string directory)
    {
        var gallery = Path.Combine(directory, "SoundGallery");
        var path = Path.Combine(gallery, "Fynni Gem spawn.wav");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(gallery);
            using var source = typeof(Settings).Assembly.GetManifestResourceStream("MabiStonks.FynniGem.wav")
                ?? throw new IOException("Missing bundled Fynni Gem sound.");
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write)) source.CopyTo(output);
                File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
        FynnSound ??= path;
    }
    public int ExpiryVolume { get; set; } = 100;
    public int SaleVolume { get; set; } = 100;
    public int FynnVolume { get; set; } = 100;
    public bool FynnOnlineOnly { get; set; }
    public int FynnMinutes { get; set; } = 5;
    public string? FynnSound { get; set; }
    public string? ExpirySound { get; set; }
    public string? NotificationSound { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public List<string> LeaderboardColumns { get; set; } = [];
}

internal sealed class Archive
{
    public Dictionary<string, Sale> Sales { get; set; } = [];
    public HashSet<string> SaleCharacters { get; set; } = [];
    public HashSet<string> Notifications { get; set; } = [];
    public HashSet<string> AlertedExpiries { get; set; } = [];
    public HashSet<string> AlertedItemExpiries { get; set; } = [];
    public HashSet<string> BaselineCharacters { get; set; } = [];
}

internal static class GoldDisplay
{
    public static string Format(BigInteger value) => value.ToString("N0", CultureInfo.InvariantCulture);
}

internal sealed class Sale
{
    public string CharacterId { get; set; } = "";
    public string Character { get; set; } = "";
    public string ListingId { get; set; } = "";
    public string Item { get; set; } = "";
    public string TotalPrice { get; set; } = "0";
    [System.Text.Json.Serialization.JsonIgnore]
    public BigInteger? NumericTotalPrice => BigInteger.TryParse(TotalPrice, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayTotalPrice => NumericTotalPrice is { } value ? GoldDisplay.Format(value) : "Unknown";
    public string ObservedAt { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset? ObservedInstant => DateTimeOffset.TryParse(ObservedAt, CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal, out var instant) && instant != DateTimeOffset.MinValue ? instant : null;
    [System.Text.Json.Serialization.JsonIgnore]
    public string ObservedLocal => ObservedInstant is { } at ? LocalClock.Display(at) : "Unknown";
    public string Raw { get; set; } = "";
    public bool PartiallySold { get; set; }
    public int? PartialSoldQuantity { get; set; }
}

internal sealed record IncomeDay(DateOnly Date, BigInteger Daily, BigInteger Lifetime);

internal sealed record ItemIncome(int Rank, string Item, string ItemId, BigInteger? SoldItems, BigInteger Total,
    BigInteger? AverageUnitPrice, string IconColors, string IconCategory);

internal sealed record IncomeReport(
    IReadOnlyList<IncomeDay> Days, IReadOnlyList<ItemIncome> Items, BigInteger Lifetime,
    int UnknownPrices, int UndatedSales, int UnknownItemTypes, int AverageExcluded, int UnknownQuantities);

internal sealed class Listing : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public string CharacterId { get; init; } = "";
    public string Character { get; init; } = "";
    public string ListingId { get; init; } = "";
    public string Item { get; init; } = "";
    public string ItemId { get; init; } = "";
    public JsonNode? CapturedItem { get; init; }
    public bool HasQuantityBadge => Quantity.Length > 0 && Quantity != "1";
    public string QuantityBadge => HasQuantityBadge ? Quantity : "";
    public string DisplayStatus => Status switch
    {
        "listed" => "Listed", "sold" => "Sold", "expired" => "Expired", "purchased" => "Purchased", _ => "Unknown"
    };
    public BigInteger NumericTotalPrice => BigInteger.TryParse(TotalPrice, out var value) ? value : -1;
    public string DisplayUnitPrice => "Per unit  " + FormatGold(UnitPrice);
    public string DisplayTotalPrice => "Total  " + FormatGold(TotalPrice);
    public string ShortRemaining => Status != "listed" ? "\u2014" : Expires is not { } deadline ? "Unknown" : ShortTime(deadline);
    public string ComparisonKey { get; init; } = "";
    public string Quantity { get; init; } = "";
    public string UnitPrice { get; init; } = "";
    public string TotalPrice { get; init; } = "";
    public string Status { get; init; } = "";
    public string Observed { get; init; } = "";
    public DateTimeOffset? Expires { get; init; }
    public DateTimeOffset? ItemExpires { get; init; }
    public string ItemExpiryReason { get; init; } = "";
    public string TimerReason { get; init; } = "";
    public string Raw { get; init; } = "";
    public string StableRaw { get; init; } = "";
    public string Comparison { get; set; } = "";
    public string Remaining => Status == "expired" ? "Expired" : Expires is null ? TimerReason : FormatRemaining(Expires.Value);
    public string Deadline => Expires is { } end ? LocalClock.Display(end) : "Unknown";
    public string ItemRemaining => ItemExpires is null ? ItemExpiryReason : FormatRemaining(ItemExpires.Value);
    public void UpdateRemaining()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Remaining)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ItemRemaining)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShortRemaining)));
    }
    private static string FormatGold(string raw) => BigInteger.TryParse(raw, out var gold) ? GoldDisplay.Format(gold) + " Gold" : "Unknown";

    private static string ShortTime(DateTimeOffset deadline)
    {
        var remaining = deadline - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) return "Deadline passed";
        if (remaining.TotalDays >= 1) return $"{(int)remaining.TotalDays}d {remaining.Hours}h";
        if (remaining.TotalHours >= 1) return $"{(int)remaining.TotalHours}h {remaining.Minutes}m";
        if (remaining.TotalMinutes >= 1) return $"{remaining.Minutes}m {remaining.Seconds}s";
        return $"{remaining.Seconds}s";
    }

    internal static string FormatRemaining(DateTimeOffset deadline)
    {
        var remaining = deadline - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) return "Deadline passed (estimated)";
        return $"{(int)remaining.TotalDays}d {remaining.Hours}h {remaining.Minutes}m {remaining.Seconds}s";
    }
}

internal sealed class CombatTracker
{
    private readonly object sync = new();
    private DateTimeOffset activeUntil;

    internal void Observe(JsonNode? packet, string characterId, DateTimeOffset receivedAt)
    {
        if (AuctionData.Text(packet?["schema"]) != "CombatActionPack" ||
            packet?["data"]?["actions"] is not JsonArray actions) return;
        bool involved = actions.Any(action =>
            (AuctionData.Text(action?["entity_id"]) == characterId && (action?["attacker"] is JsonObject || action?["target"] is JsonObject)) ||
            AuctionData.Text(action?["target"]?["attacker_id"]) == characterId);
        if (!involved) return;
        lock (sync)
        {
            var until = receivedAt.AddSeconds(30);
            if (until > activeUntil) activeUntil = until;
        }
    }

    internal bool IsActive(DateTimeOffset now)
    {
        lock (sync) return now < activeUntil;
    }
}

internal sealed class HarvestReminder
{
    private DateTimeOffset? last;
    public void Reset() => last = null;

    public static JsonNode? Latest(JsonNode? live, JsonNode? old) =>
        Date(old?["At"]) > Date(live?["At"]) ? old : live;

    private static DateTimeOffset Date(JsonNode? value) =>
        DateTimeOffset.TryParse(value?.ToString(), out var at) ? at : default;

    public static int CountReady(JsonArray owners, JsonNode? history, DateTimeOffset now, JsonArray? clients)
    {
        var online = clients?.OfType<JsonObject>()
            .Where(c => c["active"]?.GetValue<bool>() == true)
            .Select(c => AuctionData.Text(c["character_id"]))
            .Where(id => id.Length > 0 && id != "0").ToHashSet();
        int total = 0;
        foreach (var owner in owners.OfType<JsonObject>())
        {
            if (AuctionData.Text(owner["kind"]) != "character") continue;
            var id = AuctionData.Text(owner["id"]);
            if (online != null && !online.Contains(id)) continue;
            total += Ready(Latest(owner["fynn"], history?[id]), now);
        }
        return total;
    }

    public static int Ready(JsonNode? state, DateTimeOffset now) =>
        Date(state?["At"]) == default ? 0 : state?["Cages"]?.AsArray().Count(c =>
            Date(c?["Ready"]) is var time && time != default && time <= now) ?? 0;

    public bool Due(int count, DateTimeOffset now, int minutes, bool blocked)
    {
        if (count == 0) { Reset(); return false; }
        if (blocked || last.HasValue && now < last.Value.AddMinutes(minutes)) return false;
        last = now;
        return true;
    }
    public DateTimeOffset NextCheck(DateTimeOffset now, int minutes)
    {
        var next = now.AddSeconds(30);
        if (last.HasValue && last.Value.AddMinutes(minutes) is var due && due > now && due < next) return due;
        return next;
    }
}

internal sealed class DeferredAlerts
{
    private readonly Queue<(bool Expiry, string Message)> pending = [];

    internal void Clear() => pending.Clear();
    internal void Add(bool expiry, string message) => pending.Enqueue((expiry, message));

    internal List<(bool Expiry, string Message)> TakeReady(bool inCombat)
    {
        var ready = new List<(bool Expiry, string Message)>();
        while (!inCombat && pending.TryDequeue(out var alert)) ready.Add(alert);
        return ready;
    }
}

// Live client discovery can precede creation of a player record on a new server.
internal sealed class AuctionAvailability
{
    private HashSet<string>? players;
    private readonly HashSet<string> waiting = new(StringComparer.Ordinal);

    internal IEnumerable<string> UpdatePlayers(CatalogPlayer[] catalog)
    {
        players = catalog.Select(p => p?.Id ?? "").ToHashSet(StringComparer.Ordinal);
        return waiting.Where(players.Contains).ToArray();
    }

    internal bool IsMissing(string id, HttpRequestException error) =>
        error.StatusCode == System.Net.HttpStatusCode.NotFound && players != null && !players.Contains(id);

    internal void WaitFor(string id) => waiting.Add(id);
    internal void Received(string owner, Func<string, string> resolveOwner) =>
        waiting.RemoveWhere(id => resolveOwner(id) == owner);

    internal string Summary(int tracked)
    {
        if (waiting.Count == 0) return $"Connected \u00B7 auctions refreshed {LocalClock.Display(DateTimeOffset.Now)}";
        string label = tracked == 1 ? "character" : "characters";
        return $"Connected \u00B7 waiting for this server to observe {waiting.Count} of {tracked} tracked {label}. Auction history is preserved.";
    }
}

internal static class AuctionData
{
    internal static string InventoryOwnerKey(string alias, string ownerId) =>
        string.IsNullOrWhiteSpace(alias) ? "owner/" + ownerId : alias;

    internal static bool IncludeInventoryOwner(string kind, string name, bool complete, string baseline, bool bagless = false)
    {
        if (complete || !string.IsNullOrWhiteSpace(baseline)) return true;
        if (bagless && kind is ("pet" or "companion" or "partner")) return false;
        return true;
    }

    internal static string RosterRestriction(System.Text.Json.Nodes.JsonObject row)
    {
        var notes = new List<string>();
        if (row["race_conflict"]?.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) == true)
            notes.Add("Conflicting species records");
        if (Text(row["capability"]) == "unknown" && Text(row["coverage"]) == "unobserved" && notes.Count == 0)
            notes.Add("Bag availability unknown");
        if (row["observed_expansion"] is JsonObject expansion &&
            (Text(expansion["width"]) != "0" || Text(expansion["height"]) != "0"))
            notes.Add($"Bag expanded by {Text(expansion["width"])} columns, {Text(expansion["height"])} rows");
        if (Text(row["race_inventory"]?["premium"]) == "true")
            notes.Add("Premium pet (current access unknown)");
        var access = row["access"];
        if (access?["inventory_route"]?.ToString() == "blocked")
            notes.Add(Text(access["reason"]));
        string cap = Text(access?["cap_calendar"]);
        if (cap.Length > 0)
            notes.Add(Text(access?["status_at_login"]) == "elapsed"
                ? $"Summon deadline {cap} game time (already past at channel login)"
                : $"Summon deadline {cap} game time");
        string deletion = Text(row["delete_code"]);
        if (deletion == "2")
            notes.Add("Deletion enabled");
        else if (deletion == "1")
        {
            string date = Text(row["delete_calendar"]);
            notes.Add(date.Length > 0 ? $"Deletion scheduled {date} game time" : "Pending deletion");
        }
        else if (deletion is not ("" or "0"))
            notes.Add("Deletion status unknown");
        return string.Join(", ", notes);
    }

    internal static bool NeverScanned(string kind, bool complete, string baseline, string coverage = "") =>
        kind != "bank" && !complete && coverage != "partial" && string.IsNullOrWhiteSpace(baseline);

    private static readonly Lazy<Dictionary<string, string>> ManualFormNames = new(() =>
    {
        using var resource = typeof(AuctionData).Assembly.GetManifestResourceStream("ManualFormNames.json")
            ?? throw new InvalidOperationException("Manual form names are unavailable.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(resource) ?? [];
    });

    internal static string Text(JsonNode? n) => n?.ToString() ?? "";

    internal static bool UpdateCharacterNames(Dictionary<string, string> names, CatalogPlayer[] players, JsonArray clients)
    {
        bool changed = false;
        foreach (var player in players)
            changed |= UpdateCharacterName(names, player?.Id ?? "", player?.Name ?? "");
        foreach (var client in clients)
            changed |= UpdateCharacterName(names, Text(client?["character_id"]), Text(client?["name"]));
        return changed;
    }

    private static bool UpdateCharacterName(Dictionary<string, string> names, string id, string name)
    {
        if (id.Length == 0) return false;
        if (name.Length == 0 || name == id) return names.TryAdd(id, id);
        if (names.GetValueOrDefault(id) == name) return false;
        names[id] = name;
        return true;
    }

    internal static bool RememberTrackedNames(Settings settings, Dictionary<string, string> names)
    {
        bool changed = false;
        foreach (string id in settings.Tracked)
            if (names.TryGetValue(id, out string? name) && name.Length > 0 && name != id &&
                (!settings.CharacterNames.TryGetValue(id, out string? old) || old != name))
            {
                settings.CharacterNames[id] = name;
                changed = true;
            }
        return changed;
    }
    internal static string EntryName(JsonNode? entry)
    {
        var name = Text(entry?["item"]?["info"]?["item_name"]);
        if (name.Length == 0) name = Text(entry?["listing"]?["name"]);
        var id = Text(entry?["item"]?["info"]?["item_id"]);
        name = name.Length > 0 ? name : id.Length > 0 ? $"Item {id}" : "Unknown item";
        var item = entry?["item"];
        if (item is not null && name is "Blacksmith Manual" or "Sewing Pattern" &&
            MetadataEnchant(item, "FORMID", out int formId) && formId > 0)
            name = ManualFormNames.Value.GetValueOrDefault(formId.ToString(CultureInfo.InvariantCulture), $"{name} - Form #{formId}");
        var options = entry?["item"]?["options"];
        string prefix = EnchantLabel(options, "prefix"), suffix = EnchantLabel(options, "suffix");
        return string.Join(" ", new[] { prefix, name, suffix }.Where(x => x.Length > 0));
    }

    private static string EnchantLabel(JsonNode? options, string slot)
    {
        string id = Text(options?["enchant_" + slot]);
        if (id.Length == 0 || id == "0") return "";
        string name = Text(options?["enchant_" + slot + "_name"]);
        return name.Length > 0 ? name : $"Enchant #{id}";
    }

    private static bool MetadataEnchant(JsonNode item, string key, out int value)
    {
        value = 0;
        int? found = null;
        foreach (var metadata in new[] { item["metadata"], item["metadata_2"] })
        {
            if (metadata is null) continue;
            if (metadata is not JsonObject obj) return false;
            if (!obj.TryGetPropertyValue(key, out var raw)) continue;
            if (!int.TryParse(Text(raw), NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ||
                parsed < 0 || parsed > ushort.MaxValue || (found.HasValue && found != parsed)) return false;
            found = parsed;
        }
        value = found ?? 0;
        return true;
    }

    private static string ComparisonIdentity(JsonNode? item)
    {
        var info = item?["info"];
        string id = Text(info?["item_id"]);
        if (item is null || id.Length == 0 || id == "0") return "";
        string category = Text(info?["category"]);
        if (item["upgrades"] is JsonArray upgrades)
        {
            bool echo = category.Contains("/echostone/", StringComparison.OrdinalIgnoreCase);
            if (upgrades.Any(upgrade => Text(upgrade?["type"]) == "7" ||
                Text(upgrade?["type_name"]) == "reforge" ||
                (echo && Text(upgrade?["type"]) == "8"))) return "";
        }
        else if (item["upgrades"] is not null)
            throw new JsonException("Item upgrades must be an array.");
        if (id is "62005" or "62059" || category.Contains("/enchantscroll/", StringComparison.OrdinalIgnoreCase))
        {
            if (!MetadataEnchant(item, "ENPFIX", out int prefix) || !MetadataEnchant(item, "ENSFIX", out int suffix) ||
                (prefix == 0) == (suffix == 0)) return "";
            return $"scroll:{id}:{prefix}:{suffix}";
        }
        string amuletStat = "";
        if (id == "5160381" || Text(info?["item_name"]).Contains("Amulet", StringComparison.OrdinalIgnoreCase))
        {
            if (!MetadataEnchant(item, "MIETBI", out int stat) || stat == 0) return "";
            amuletStat = $":amulet:{stat}";
        }
        var options = item["options"];
        if (options is null)
            return category.Contains("/equip/", StringComparison.OrdinalIgnoreCase) ? "" : $"item:{id}{amuletStat}";
        string pre = Text(options["enchant_prefix"]), suf = Text(options["enchant_suffix"]);
        if (!int.TryParse(pre, NumberStyles.None, CultureInfo.InvariantCulture, out int p) || p < 0 || p > ushort.MaxValue ||
            !int.TryParse(suf, NumberStyles.None, CultureInfo.InvariantCulture, out int s) || s < 0 || s > ushort.MaxValue)
            return "";
        return p == 0 && s == 0 ? $"item:{id}{amuletStat}" : $"item:{id}:{p}:{s}{amuletStat}";
    }

    internal static Listing ParseListing(string id, string name, JsonNode entry, string observed, string serverTimezone = "")
    {
        var listing = entry["listing"];
        var info = entry["item"]?["info"];
        DateTimeOffset? deadline = DateTimeOffset.TryParse(Text(entry["expires_at_utc"]), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
        var stable = entry.DeepClone();
        stable.AsObject().Remove("remaining_seconds");
        string itemName = EntryName(entry);
        string comparisonKey = ComparisonIdentity(entry["item"]);
        var (itemDeadline, itemReason) = ItemDeadline(entry["item"], serverTimezone);
        if (itemName is "Blacksmith Manual" or "Sewing Pattern") comparisonKey = "";
        else if (comparisonKey.Length > 0) comparisonKey += ":name:" + itemName;
        return new Listing
        {
            CharacterId = id, Character = name, ListingId = Text(listing?["listing_id"]),
            Item = itemName, ItemId = Text(info?["item_id"]), CapturedItem = entry["item"], ComparisonKey = comparisonKey,
            Quantity = Text(info?["amount"]) is "0" ? "1" : Text(info?["amount"]),
            UnitPrice = Text(listing?["unit_price"]), TotalPrice = Text(listing?["total_price"]),
            Status = Text(entry["observed_status"]), Observed = observed, Expires = deadline,
            ItemExpires = itemDeadline, ItemExpiryReason = itemReason,
            TimerReason = Text(entry["timer_reason"]), Raw = entry.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
            StableRaw = stable.ToJsonString()
        };
    }

    internal static (DateTimeOffset? Deadline, string Reason) ItemDeadline(JsonNode? item, string serverTimezone)
    {
        if (!Text(item?["info"]?["category"]).Contains("/expiring/", StringComparison.OrdinalIgnoreCase))
            return (null, "");
        string raw = Text(item?["options"]?["unknown"]?["+68"]);
        if (!raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
            !uint.TryParse(raw.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint seconds) ||
            seconds == 0 || seconds == uint.MaxValue)
            return (null, "Unknown");
        if (serverTimezone.Length == 0) return (null, "Timezone unknown");
        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(serverTimezone);
            var local = new DateTime(1971, 1, 1).AddSeconds(seconds);
            if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local)) return (null, "Ambiguous time");
            return (new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone)), "");
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentOutOfRangeException)
        {
            return (null, "Invalid timezone or time");
        }
    }

    internal static void CompareListings(IEnumerable<Listing> listings)
    {
        var rows = listings.ToList();
        foreach (var row in rows) row.Comparison = "";
        foreach (var group in rows.Where(x => x.Status == "listed" && x.ComparisonKey.Length > 0)
                     .GroupBy(x => x.ComparisonKey))
        {
            var entries = group.ToList();
            foreach (var entry in entries)
            {
                if (!BigInteger.TryParse(entry.UnitPrice, out var price)) continue;
                var otherPrices = entries.Where(x => !ReferenceEquals(x, entry) &&
                        (x.CharacterId != entry.CharacterId || x.ListingId.Length == 0 || entry.ListingId.Length == 0 || x.ListingId != entry.ListingId))
                    .Select(x => (Listing: x, Price: BigInteger.TryParse(x.UnitPrice, out var parsed) ? (BigInteger?)parsed : null))
                    .Where(x => x.Price.HasValue).ToArray();
                if (otherPrices.Length == 0) continue;
                entry.Comparison = otherPrices.Any(x => x.Price < price && x.Listing.CharacterId == entry.CharacterId) ? "Undercut by your own listing" :
                    otherPrices.Any(x => x.Price < price) ? "Undercut by another character" :
                    otherPrices.Any(x => x.Price > price && x.Listing.CharacterId == entry.CharacterId) ? "Undercutting your own listing" :
                    otherPrices.Any(x => x.Price > price) ? "Undercutting another character" :
                    otherPrices.Any(x => x.Listing.CharacterId == entry.CharacterId) ? "Same price as your other listing" : "Same price as another character";
            }
        }
    }

    private sealed record SaleNotice(string Key, DateTimeOffset At);

    private static IEnumerable<SaleNotice> SaleNotices(string id, JsonNode? auction)
    {
        var occurrences = new Dictionary<string, int>();
        foreach (var change in auction?["history"]?.AsArray() ?? [])
        {
            if (Text(change?["source"]) != "AuctionStatusNotification" || Text(change?["change"]) != "notification" ||
                Text(change?["notification"]?["code"]) != "2" ||
                !ObservationTime(Text(change?["observed_at"]), out var at)) continue;
            string key = id + ":" + change!.ToJsonString();
            int occurrence = occurrences.GetValueOrDefault(key);
            occurrences[key] = occurrence + 1;
            yield return new(key + ":" + occurrence, at);
        }
    }

    internal static List<string> ObserveNotifications(HashSet<string> seen, string id, string name, JsonNode? auction, bool baseline,
        DateTimeOffset? startedAt = null) =>
        SaleNotices(id, auction).Where(notice => seen.Add(notice.Key) && (!baseline ||
            startedAt is { } start && notice.At >= start)).Select(_ => $"{name} item sold.").ToList();

    private static bool ObservationTime(string value, out DateTimeOffset at) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out at);

    internal static bool HasUnhandledSale(JsonNode? auction)
    {
        if (auction is null) return false;
        if ((auction["listings"]?.AsArray() ?? []).Any(entry => Text(entry?["observed_status"]) == "sold"))
            return true;

        var notifications = (auction["history"]?.AsArray() ?? []).Where(change =>
            Text(change?["source"]) == "AuctionStatusNotification" &&
            Text(change?["change"]) == "notification" &&
            Text(change?["notification"]?["code"]) == "2");
        foreach (var notification in notifications)
        {
            if (!DateTimeOffset.TryParse(Text(auction["observed_at"]), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var snapshotAt) ||
                !DateTimeOffset.TryParse(Text(notification?["observed_at"]), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var notificationAt))
                throw new JsonException("Auction snapshot or sale notification has an invalid observation time.");
            if (notificationAt > snapshotAt) return true;
        }
        return false;
    }

    internal static void MoveAccountArchive(Archive archive, string main, string name, IReadOnlySet<string> aliases)
    {
        foreach (var pair in archive.Sales.Where(pair => aliases.Contains(pair.Value.CharacterId)).ToArray())
        {
            var sale = pair.Value;
            archive.Sales.Remove(pair.Key);
            string key = main + ":" + sale.ListingId;
            sale.CharacterId = main;
            sale.Character = name;
            if (!archive.Sales.TryGetValue(key, out var existing))
            {
                archive.Sales[key] = sale;
                continue;
            }
            if (sale.PartiallySold && !existing.PartiallySold)
            {
                existing.PartiallySold = true;
                existing.PartialSoldQuantity = sale.PartialSoldQuantity;
            }
            if (sale.ObservedAt.Length > 0 && (existing.ObservedAt.Length == 0 ||
                StringComparer.Ordinal.Compare(sale.ObservedAt, existing.ObservedAt) < 0))
                existing.ObservedAt = sale.ObservedAt;
        }
        MoveTokens(archive.AlertedExpiries);
        MoveTokens(archive.AlertedItemExpiries);
        MoveTokens(archive.Notifications);
        foreach (var owners in new[] { archive.SaleCharacters, archive.BaselineCharacters })
            foreach (string alias in aliases)
                if (owners.Remove(alias)) owners.Add(main);

        void MoveTokens(HashSet<string> tokens)
        {
            foreach (string token in tokens.ToArray())
            {
                int split = token.IndexOf(':');
                if (split < 0 || !aliases.Contains(token[..split])) continue;
                tokens.Remove(token);
                tokens.Add(main + token[split..]);
            }
        }
    }

    internal static void ObserveAuction(Archive archive, HashSet<string> sessionBaselines, string id, string name,
        JsonNode? auction, IEnumerable<Listing> listings, DateTimeOffset now)
    {
        bool baseline = !sessionBaselines.Contains(id);
        if (auction is not null)
        {
            RecordSales(archive, id, name, auction);
            ResolvePartialSales(archive, id, auction);
        }
        if (baseline)
        {
            foreach (var listing in DueExpiries(archive, listings, now))
                archive.AlertedExpiries.Add(listing.CharacterId + ":" + listing.ListingId);
            sessionBaselines.Add(id);
        }
    }

    private static List<Sale> ResolvePartialSales(Archive archive, string characterId, JsonNode auction)
    {
        var changed = new List<Sale>();
        var entries = (auction["history"]?.AsArray() ?? []).Select(change => change?["entry"])
            .Concat(auction["listings"]?.AsArray() ?? []);
        foreach (var entry in entries)
        {
            if (Text(entry?["observed_status"]) != "listed") continue;
            var listing = entry?["listing"];
            string priorId = Text(listing?["unknown_6"]);
            if (priorId.Length == 0 || priorId == "0" || priorId == Text(listing?["listing_id"]) ||
                !archive.Sales.TryGetValue(characterId + ":" + priorId, out var sale) ||
                (sale.PartiallySold && sale.PartialSoldQuantity is > 0))
                continue;
            var original = JsonNode.Parse(sale.Raw);
            var previous = original?["listing"];
            string entityId = Text(previous?["item_entity_id"]);
            string itemId = Text(original?["item"]?["info"]?["item_id"]);
            string unitPrice = Text(previous?["unit_price"]);
            if (entityId.Length == 0 || entityId == "0" || entityId != Text(listing?["item_entity_id"]) ||
                itemId.Length == 0 || itemId == "0" || itemId != Text(entry?["item"]?["info"]?["item_id"]) ||
                unitPrice.Length == 0 || unitPrice != Text(listing?["unit_price"]) ||
                !int.TryParse(Text(original?["item"]?["info"]?["amount"]), out int originalAmount) ||
                !int.TryParse(Text(entry?["item"]?["info"]?["amount"]), out int remaining) ||
                !int.TryParse(Text(listing?["unknown_5"]), out int sold) ||
                originalAmount <= 0 || remaining <= 0 || sold <= 0 || (long)remaining + sold != originalAmount)
                continue;
            sale.PartiallySold = true;
            sale.PartialSoldQuantity = sold;
            changed.Add(sale);
        }
        return changed;
    }

    internal static void RecordSales(Archive archive, string characterId, string character, JsonNode auction)
    {
        foreach (var change in auction["history"]?.AsArray() ?? [])
        {
            var entry = change?["entry"];
            if (Text(entry?["observed_status"]) == "sold")
                RecordSale(archive, characterId, character, entry!, Text(change?["observed_at"]));
        }
        foreach (var entry in auction["listings"]?.AsArray() ?? [])
            if (Text(entry?["observed_status"]) == "sold")
                RecordSale(archive, characterId, character, entry!, Text(auction["observed_at"]));
    }

    internal static bool HasExpiredListing(IEnumerable<Listing> listings, DateTimeOffset now) =>
        listings.Any(x => IsExpired(x, now));

    internal static List<Listing> DueExpiries(Archive archive, IEnumerable<Listing> listings, DateTimeOffset now) =>
        listings.Where(x => IsExpired(x, now) &&
            x.ListingId.Length > 0 && x.ListingId != "0" &&
            !archive.AlertedExpiries.Contains(x.CharacterId + ":" + x.ListingId)).ToList();

    internal static bool HasUpcomingListingExpiry(Archive archive, IEnumerable<Listing> listings,
        DateTimeOffset now, DateTimeOffset firstObserved)
    {
        var windowEnd = firstObserved.AddMinutes(5);
        return now < windowEnd && listings.Any(row => row.Status == "listed" && row.Expires is { } expires &&
            expires > now && expires <= windowEnd && row.ListingId.Length > 0 && row.ListingId != "0" &&
            !archive.AlertedExpiries.Contains(row.CharacterId + ":" + row.ListingId));
    }

    private static bool IsExpired(Listing listing, DateTimeOffset now) =>
        listing.Status == "expired" || (listing.Status == "listed" && listing.Expires.HasValue && listing.Expires.Value <= now);

    internal static List<Listing> DueItemExpiries(Archive archive, IEnumerable<Listing> listings, DateTimeOffset now) =>
        listings.Where(x => x.Status == "listed" && x.ItemExpires.HasValue &&
            x.ItemExpires.Value - now < TimeSpan.FromHours(24) &&
            x.ListingId.Length > 0 && x.ListingId != "0" &&
            !archive.AlertedItemExpiries.Contains(x.CharacterId + ":" + x.ListingId)).ToList();

    internal static string ExpiryMessage(IReadOnlyList<Listing> batch)
    {
        if (batch.Count == 1) return $"{batch[0].Character} listing expired.";
        string owners = string.Join(", ", batch.GroupBy(row => row.CharacterId)
            .Select(group => group.First().Character));
        return $"{batch.Count} auction listings reached expiry across {owners}.";
    }

    private static void RecordSale(Archive archive, string id, string character, JsonNode entry, string at)
    {
        var listingId = Text(entry["listing"]?["listing_id"]);
        if (listingId.Length == 0 || listingId == "0") return;
        var key = id + ":" + listingId;
        if (archive.Sales.TryGetValue(key, out var existing))
        {
            string name = EntryName(entry);
            if ((existing.Item == "Enchant Scroll" || existing.Item == "Exclusive Enchant Scroll") &&
                name.EndsWith(" " + existing.Item, StringComparison.Ordinal))
                existing.Item = name;
            else if ((existing.Item == "Blacksmith Manual" || existing.Item == "Sewing Pattern") &&
                     name.StartsWith(existing.Item + " - ", StringComparison.Ordinal))
                existing.Item = name;
            return;
        }
        var sale = new Sale
        {
            CharacterId = id, Character = character, ListingId = listingId, Item = EntryName(entry),
            TotalPrice = Text(entry["listing"]?["total_price"]), ObservedAt = at,
            Raw = entry.ToJsonString(new JsonSerializerOptions { WriteIndented = true })
        };
        archive.Sales[key] = sale;
    }

    internal static BigInteger Total(IEnumerable<Sale> sales) =>
        sales.Aggregate(BigInteger.Zero, (sum, sale) => sum + (BigInteger.TryParse(sale.TotalPrice, out var price) ? price : BigInteger.Zero));

    internal static IncomeReport BuildIncomeReport(IEnumerable<Sale> sales, TimeZoneInfo timezone)
    {
        var days = new SortedDictionary<DateOnly, BigInteger>();
        var appearances = new Dictionary<(string Id, string Name), (DateTimeOffset Observed, string Colors, string Category)>();
        var items = new Dictionary<(string Id, string Name), (string Name, string Id, BigInteger SoldItems, bool HasQuantity, BigInteger Total, BigInteger AverageTotal, BigInteger Units)>();
        BigInteger lifetime = BigInteger.Zero;
        int unknownPrices = 0, undatedSales = 0, unknownItemTypes = 0, averageExcluded = 0, unknownQuantities = 0;
        foreach (var sale in sales)
        {
            bool knownPrice = BigInteger.TryParse(sale.TotalPrice, NumberStyles.Integer, CultureInfo.InvariantCulture, out var price) && price >= 0;
            if (knownPrice) lifetime += price;
            else { unknownPrices++; price = BigInteger.Zero; }

            if (DateTimeOffset.TryParse(sale.ObservedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var observed))
            {
                if (knownPrice)
                {
                    var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(observed, timezone).DateTime);
                    days[date] = days.GetValueOrDefault(date) + price;
                }
            }
            else undatedSales++;

            string itemId = "", amountText = "", iconColors = "", iconCategory = "";
            try
            {
                if (JsonNode.Parse(sale.Raw) is JsonObject entry &&
                    entry["item"] is JsonObject item && item["info"] is JsonObject info)
                {
                    itemId = Text(info["item_id"]);
                    amountText = Text(info["amount"]);
                    iconCategory = Text(info["category"]);
                    iconColors = string.Join(",", (info["colors"] as JsonArray ?? []).Select(Text));
                }
            }
            catch (JsonException) { }
            if (!ulong.TryParse(itemId, NumberStyles.None, CultureInfo.InvariantCulture, out var numericId) || numericId == 0)
            {
                itemId = "";
                unknownItemTypes++;
            }
            string name = string.IsNullOrWhiteSpace(sale.Item) ? "Unknown item" : sale.Item;
            string normalizedId = itemId.Length > 0 ? numericId.ToString(CultureInfo.InvariantCulture) : "";
            var key = (normalizedId, name.ToUpperInvariant());
            if (!appearances.TryGetValue(key, out var appearance) ||
                (iconColors.Length > 0 && (appearance.Colors.Length == 0 || observed > appearance.Observed)) ||
                (iconColors.Length == 0 && appearance.Colors.Length == 0 && iconCategory.Length > 0 &&
                    (appearance.Category.Length == 0 || observed > appearance.Observed)))
                appearances[key] = (observed, iconColors, iconCategory);
            var group = items.GetValueOrDefault(key, (Name: name, Id: normalizedId, SoldItems: BigInteger.Zero, HasQuantity: false,
                Total: BigInteger.Zero, AverageTotal: BigInteger.Zero, Units: BigInteger.Zero));
            BigInteger units;
            bool knownUnits;
            if (sale.PartiallySold)
            {
                knownUnits = sale.PartialSoldQuantity is int quantity && quantity > 0;
                units = knownUnits ? sale.PartialSoldQuantity.GetValueOrDefault() : BigInteger.Zero;
            }
            else
            {
                knownUnits = BigInteger.TryParse(amountText, NumberStyles.None, CultureInfo.InvariantCulture, out units) && units >= 0;
                if (knownUnits && units.IsZero) units = BigInteger.One;
            }
            if (!knownUnits) unknownQuantities++;
            bool includeAverage = knownPrice && knownUnits && !sale.PartiallySold;
            if (!includeAverage) averageExcluded++;
            items[key] = (group.Name, group.Id, group.SoldItems + (knownUnits ? units : BigInteger.Zero), group.HasQuantity || knownUnits, group.Total + price,
                group.AverageTotal + (includeAverage ? price : BigInteger.Zero),
                group.Units + (includeAverage ? units : BigInteger.Zero));
        }

        BigInteger running = BigInteger.Zero;
        var incomeDays = days.Select(day => new IncomeDay(day.Key, day.Value, running += day.Value)).ToList();
        var leaderboard = items.Select(pair =>
            {
                var item = pair.Value;
                var appearance = appearances[pair.Key];
                return new ItemIncome(0, item.Name, item.Id, item.HasQuantity ? item.SoldItems : null, item.Total,
                    item.Units.IsZero ? null : RoundUnitPrice(item.AverageTotal, item.Units), appearance.Colors, appearance.Category);
            })
            .OrderByDescending(item => item.Total).ThenBy(item => item.Item, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.ItemId, StringComparer.Ordinal)
            .Select((item, index) => item with { Rank = index + 1 }).ToList();
        return new IncomeReport(incomeDays, leaderboard, lifetime, unknownPrices, undatedSales, unknownItemTypes, averageExcluded, unknownQuantities);
    }

    private static BigInteger RoundUnitPrice(BigInteger total, BigInteger units)
    {
        var rounded = BigInteger.DivRem(total, units, out var remainder);
        return remainder * 2 >= units ? rounded + BigInteger.One : rounded;
    }
}
