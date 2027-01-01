using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using System.Net;
using System.Net.Sockets;
using TuanTimer;

static void CheckUiEncoding([System.Runtime.CompilerServices.CallerFilePath] string source = "")
{
    var root = Directory.GetParent(source)!.Parent!.FullName;
    var utf8 = new UTF8Encoding(false, true);
    foreach (var path in Directory.EnumerateFiles(root))
    {
        if (Path.GetExtension(path) is not (".cs" or ".xaml")) continue;
        var text = utf8.GetString(File.ReadAllBytes(path));
        Check(!System.Text.RegularExpressions.Regex.IsMatch(text,
            """\uFFFD|\u00C2[\u0080-\u00BF]|\u00C3[\u0080-\u00BF]|\u00E2[\u0080-\u009F\u20AC\u0152]|" \?"|[}] \? [{]"""),
            $"Possible damaged UI text in {Path.GetFileName(path)}. Check UTF-8 and use Unicode escapes for symbols.");
    }
}
CheckUiEncoding();
var sidebarSettings = new Settings();
sidebarSettings.SidebarOrder = sidebarSettings.MoveCharacter(["", "a", "b", "c"], "c", "a");
Check(sidebarSettings.SidebarOrder.SequenceEqual(["c", "a", "b"]), "drag upward");
sidebarSettings = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(sidebarSettings))!;
Check(sidebarSettings.MoveCharacter(["", "c", "b"], "c", "b").SequenceEqual(["b", "a", "c"]), "filtered drag preserves hidden positions");
Check(sidebarSettings.MoveCharacter(["", "c", "a", "b"], "c", "").SequenceEqual(["c", "a", "b"]), "All stays pinned");

var galleryTest = Directory.CreateTempSubdirectory("StonksGallery-");
try
{
    var fresh = new Settings();
    fresh.InstallFynnSound(galleryTest.FullName);
    var sound = File.ReadAllBytes(fresh.FynnSound!);
    Check(fresh.FynnAlert == "Sound" && sound.Length > 44 && sound.AsSpan(0, 4).SequenceEqual("RIFF"u8),
        "Install the bundled Fynn alert on first run");
    var custom = new Settings { FynnAlert = "Speech", FynnSound = "custom.wav" };
    File.WriteAllText(fresh.FynnSound!, "existing");
    custom.InstallFynnSound(galleryTest.FullName);
    Check(custom.FynnAlert == "Speech" && custom.FynnSound == "custom.wav" && File.ReadAllText(fresh.FynnSound!) == "existing",
        "Preserve custom alerts and existing gallery files");
    var muted = new Settings { FynnAlert = "Off" };
    muted.InstallFynnSound(galleryTest.FullName);
    Check(muted.FynnAlert == "Off", "Keep disabled reminders off");
}
finally { galleryTest.Delete(true); }

var harvest = new HarvestReminder();
var harvestTime = DateTimeOffset.Parse("2026-12-26T12:00:00Z");
var ripe = JsonNode.Parse("""{"At":"2026-12-26T10:00:00Z","Cages":[{"Ready":"2026-12-26T12:00:00Z"},{"Ready":"2026-12-26T14:00:00Z"},{},{"Ready":"0001-01-01T00:00:00Z"}]}""");
var cageOwners = JsonNode.Parse("""[{"kind":"character","id":"1"},{"kind":"character","id":"2"}]""")!.AsArray();
var cageHistory = new JsonObject { ["1"] = ripe!.DeepClone(), ["2"] = ripe.DeepClone() };
var cageClients = JsonNode.Parse("""[{"character_id":"1","active":true},{"character_id":"2","active":false}]""")!.AsArray();
Check(HarvestReminder.CountReady(cageOwners, cageHistory, harvestTime, null) == 2 &&
    HarvestReminder.CountReady(cageOwners, cageHistory, harvestTime, cageClients) == 1 &&
    HarvestReminder.CountReady(cageOwners, cageHistory, harvestTime, new JsonArray()) == 0,
    "Online cage reminders must exclude inactive and disconnected characters.");
var picked = JsonNode.Parse("""{"At":"2026-12-26T12:00:01Z","Cages":[]}""");
Check(HarvestReminder.Ready(ripe, harvestTime.AddSeconds(-1)) == 0 &&
    HarvestReminder.Ready(ripe, harvestTime) == 1, "Only ripe cages count");
Check(HarvestReminder.Ready(HarvestReminder.Latest(picked, ripe), harvestTime) == 0, "Harvest replaces old snapshot");
Check(harvest.Due(3, harvestTime, 5, false) && !harvest.Due(2, harvestTime.AddSeconds(299), 5, false) &&
    harvest.Due(1, harvestTime.AddMinutes(5), 5, false), "One reminder per interval across cages");
Check(!harvest.Due(0, harvestTime.AddMinutes(6), 5, false) &&
    !harvest.Due(1, harvestTime.AddMinutes(7), 5, true) &&
    harvest.Due(1, harvestTime.AddMinutes(8), 5, false), "Harvest resets and combat suppresses reminders");
Console.WriteLine("Fynn reminder checks passed.");

var sampleTime = new Sale { ObservedAt = "2026-12-17T19:54:25.8190425Z" };
Check(sampleTime.ObservedLocal == new DateTimeOffset(2026,12,17,19,54,25,TimeSpan.Zero)
    .ToLocalTime().ToString("MM/dd/yy h:mm:ss tt", System.Globalization.CultureInfo.InvariantCulture), "Local sale timestamp");
Check(new Sale { ObservedAt = "2026-12-17T14:54:25.8190425-05:00" }.ObservedLocal == sampleTime.ObservedLocal, "Equivalent offsets");
Check(new Sale { TotalPrice = "14999998" }.DisplayTotalPrice == "14,999,998", "Comma grouped sale");
Check(new Sale { TotalPrice = "999" }.NumericTotalPrice < new Sale { TotalPrice = "1000" }.NumericTotalPrice, "Numeric sale sorting");
Check(new Sale { TotalPrice = "" }.DisplayTotalPrice == "Unknown", "Missing price stays unknown");
Check(new Sale().ObservedLocal == "Unknown", "Missing sale timestamp");

static void Check(bool value, string message)
{
    if (!value) throw new Exception(message);
}

Check(AuctionData.IncludeInventoryOwner("companion", "0:ABC123", false, ""), "A generated name does not prove baglessness");
Check(AuctionData.InventoryOwnerKey("", "1") != AuctionData.InventoryOwnerKey("", "2"), "Missing aliases stay separate");
Check(AuctionData.InventoryOwnerKey("account 123", "1") == AuctionData.InventoryOwnerKey("account 123", "2"), "Verified aliases group owners");
foreach (var kind in new[]{"pet","companion","partner"})
{
    Check(!AuctionData.IncludeInventoryOwner(kind, "Any name", false, "", true), "Explicitly bagless owner");
    Check(AuctionData.IncludeInventoryOwner(kind, "Whale999996", false, "") &&
        AuctionData.IncludeInventoryOwner(kind, "Any name", false, "2026-12-29T10:00:00Z", true) &&
        AuctionData.IncludeInventoryOwner(kind, "Any name", true, "", true), "Keep unknown and scanned owners");
}
Check(AuctionData.IncludeInventoryOwner("character", "Any name", false, "", true), "Always keep characters");
Check(AuctionData.RosterRestriction(new System.Text.Json.Nodes.JsonObject {
    ["access"] = new System.Text.Json.Nodes.JsonObject { ["cap_calendar"] = "2027-01-01 01:02:03", ["inventory_route"] = "unknown" }
}) == "Summon deadline 2027-01-01 01:02:03 game time", "Summon deadline must not imply bag access");
Check(AuctionData.RosterRestriction(new System.Text.Json.Nodes.JsonObject {
    ["access"] = new System.Text.Json.Nodes.JsonObject { ["cap_calendar"] = "2020-01-01 00:00:00", ["status_at_login"] = "elapsed" }
}).Contains("already past at channel login"), "Cap status records when it was observed");
Check(AuctionData.RosterRestriction(new System.Text.Json.Nodes.JsonObject { ["race_conflict"] = true }).Contains("Conflicting species"), "Conflicting species must stay visible");
Check(AuctionData.RosterRestriction(new System.Text.Json.Nodes.JsonObject { ["capability"] = "unknown", ["coverage"] = "unobserved" }).Contains("availability unknown"), "Uncertain bag eligibility stays visible");
foreach (var (code, expected) in new[] { (0, ""), (1, "Pending deletion"), (2, "Deletion enabled"), (255, "Deletion status unknown") })
    Check(AuctionData.RosterRestriction(new System.Text.Json.Nodes.JsonObject { ["delete_code"] = code }) == expected, "Roster deletion state");
Check(!AuctionData.NeverScanned("pet", false, "", "partial"), "Delta-only pet has partial coverage");
Check(AuctionData.NeverScanned("character", false, ""), "Roster-only character needs a scan");
Check(!AuctionData.NeverScanned("character", false, "2026-12-29T10:00:00Z"), "Truncated scan is not missing");
Check(!AuctionData.NeverScanned("character", true, ""), "Complete empty inventory is scanned");
Check(AuctionData.NeverScanned("companion", false, "") && AuctionData.NeverScanned("pet", false, ""),
    "Roster-only pets and companions need scans");
Check(!AuctionData.NeverScanned("pet", false, "2026-12-29T10:00:00Z") &&
    !AuctionData.NeverScanned("companion", true, "") && !AuctionData.NeverScanned("bank", false, ""),
    "Partial pets, complete companions and banks do not count as never scanned");

var windowSettings = new Settings { WindowLeft = -200, WindowTop = 100, WindowWidth = 1000, WindowHeight = 700, WindowMaximized = true,
    LeaderboardColumns = ["Item", "AverageUnitPrice", "Total"] };
var restoredSettings = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(windowSettings))!;
Check(restoredSettings.WindowLeft == -200 && restoredSettings.WindowTop == 100 && restoredSettings.WindowWidth == 1000 &&
    restoredSettings.WindowHeight == 700 && restoredSettings.WindowMaximized &&
    restoredSettings.LeaderboardColumns.SequenceEqual(windowSettings.LeaderboardColumns), "Window placement and leaderboard order must survive settings serialization.");
var availability = new AuctionAvailability();
var missingPlayer = new HttpRequestException("missing", null, HttpStatusCode.NotFound);
Check(!availability.IsMissing("a", missingPlayer), "Do not hide 404s before a successful catalog read.");
availability.UpdatePlayers(JsonSerializer.Deserialize<CatalogPlayer[]>("""[{"id":"known"}]""")!);
Check(availability.IsMissing("a", missingPlayer) && !availability.IsMissing("known", missingPlayer) &&
    !availability.IsMissing("a", new HttpRequestException("outage", null, HttpStatusCode.ServiceUnavailable)),
    "Only a 404 for an absent player should wait for observation.");
availability.WaitFor("a");
availability.WaitFor("a");
availability.WaitFor("b");
Check(availability.Summary(19).Contains("2 of 19") && !availability.UpdatePlayers([]).Any(),
    "Missing characters should wait without repeated polling or duplicate warnings.");
Check(availability.UpdatePlayers(JsonSerializer.Deserialize<CatalogPlayer[]>("""[{"id":"a"}]""")!).SequenceEqual(["a"]),
    "Newly observed players should be retried automatically.");
availability.Received("account", _ => "account");
Check(!availability.Summary(19).Contains("waiting"), "Receiving the main should clear pending aliases.");
var names = new Dictionary<string, string> { ["a"] = "a", ["b"] = "Old name", ["c"] = "Remembered" };
var knownPlayers = JsonSerializer.Deserialize<CatalogPlayer[]>("""[{"id":"a","name":"Alice","tts_phonetics":"Al","unused":{"value":1}},{"id":"b","name":"Bob"},{"id":"c","name":""}]""")!;
var liveClients = JsonNode.Parse("""[{"character_id":"b","name":"Bobby"},{"character_id":"c","name":""}]""")!.AsArray();
AuctionData.UpdateCharacterNames(names, knownPlayers, liveClients);
Check(knownPlayers[0].Phonetics == "Al" && names["a"] == "Alice" && names["b"] == "Bobby" && names["c"] == "Remembered",
    "Airgetlam player names must replace ID placeholders; live names take precedence and empty names must not erase known ones.");
var nameSettings = new Settings { Tracked = ["a", "b", "c"] };
Check(AuctionData.RememberTrackedNames(nameSettings, names) && !AuctionData.RememberTrackedNames(nameSettings, names),
    "Tracked names must be saved only when changed.");
nameSettings = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(nameSettings))!;
Check(nameSettings.CharacterNames["a"] == "Alice" && nameSettings.CharacterNames["c"] == "Remembered",
    "Tracked names must survive a restart without an Airgetlam connection.");
names["a"] = "a";
Check(!AuctionData.RememberTrackedNames(nameSettings, names) && nameSettings.CharacterNames["a"] == "Alice",
    "An ID placeholder must not erase a saved name.");
var combat = new CombatTracker();
var combatAt = DateTimeOffset.Parse("2026-12-06T21:10:42Z");
var attack = JsonNode.Parse("""{"schema":"CombatActionPack","data":{"actions":[{"entity_id":"4503599627370503","attacker":{"target_id":"npc"}},{"entity_id":"npc","target":{"attacker_id":"4503599627370503"}}]}}""");
combat.Observe(attack, "other", combatAt);
Check(!combat.IsActive(combatAt), "Combat involving other characters must not pause this character's alerts.");
combat.Observe(attack, "4503599627370503", combatAt);
Check(combat.IsActive(combatAt.AddSeconds(29)) && !combat.IsActive(combatAt.AddSeconds(30)),
    "A captured attack must defer alerts for 30 seconds.");
combat.Observe(JsonNode.Parse("""{"schema":"CombatActionPack","data":{"actions":[{"entity_id":"4503599627370503","target":{"attacker_id":"npc"}}]}}"""), "4503599627370503", combatAt.AddSeconds(20));
Check(combat.IsActive(combatAt.AddSeconds(49)) && !combat.IsActive(combatAt.AddSeconds(50)),
    "Taking a hit must extend the combat window.");
Check(!AuctionData.UpdateCharacterNames(names, [], liveClients), "Repeated discovery must leave the sidebar clean.");
var deferred = new DeferredAlerts();
deferred.Add(true,"old source");
deferred.Clear();
Check(deferred.TakeReady(false).Count==0,"Switching viewers must clear deferred alerts.");
deferred.Add(false, "Casey item sold.");
deferred.Add(true, "Alice's listings expired.");
Check(deferred.TakeReady(true).Count == 0, "Sale and expiry alerts must remain queued during combat.");
Check(deferred.TakeReady(false).SequenceEqual([(false, "Casey item sold."), (true, "Alice's listings expired.")]) &&
    deferred.TakeReady(false).Count == 0, "Deferred alerts must play once, in order, after combat.");

var auction = JsonNode.Parse("""
{
  "observed_at": "2026-12-01T10:00:00Z",
  "history": [
    {"change":"observed","observed_at":"2026-12-01T09:00:00Z","entry":{"observed_status":"sold","listing":{"listing_id":"5","total_price":"90000000000000000000"},"item":{"info":{"item_name":"Gem","item_id":42}}}},
    {"change":"not_in_snapshot","observed_at":"2026-12-01T10:00:00Z","entry":{"observed_status":"sold","listing":{"listing_id":"5","total_price":"90000000000000000000"},"item":{"info":{"item_name":"Gem","item_id":42}}}},
    {"change":"notification","observed_at":"2026-12-01T10:01:00Z","notification":{"code":2}}
  ],
  "listings": []
}
""")!;
var notificationSeen = new HashSet<string>();
var notifications = JsonNode.Parse("""{"history":[{"observed_at":"2026-12-06T16:28:57.804918Z","source":"AuctionStatusNotification","change":"notification","notification":{"entity_id":"4503599627370503","result":1,"code":2,"unknown":2}}]}""")!;
Check(AuctionData.ObserveNotifications(notificationSeen, "a", "Casey", notifications, true).Count == 0,
    "Historical notifications must be silent on the first observation.");
notifications["history"]!.AsArray().Add(JsonNode.Parse("""{"observed_at":"2026-12-06T16:29:34.612895Z","source":"AuctionStatusNotification","change":"notification","notification":{"entity_id":"4503599627370503","result":1,"code":2,"unknown":1}}"""));
notifications["history"]!.AsArray().Add(JsonNode.Parse("""{"observed_at":"2026-12-06T16:29:35Z","source":"AuctionStatusNotification","change":"notification","notification":{"code":3}}"""));
var startupSeen = new HashSet<string>();
Check(AuctionData.ObserveNotifications(startupSeen, "a", "Casey", notifications, true, DateTimeOffset.Parse("2026-12-06T16:29:00Z"))
    .SequenceEqual(["Casey item sold."]), "A notification captured after startup must alert on the first poll, but older ones must remain silent.");
Check(AuctionData.ObserveNotifications(startupSeen, "a", "Casey", notifications, false).Count == 0,
    "A notification announced on the first poll must not replay.");
Check(AuctionData.ObserveNotifications(new HashSet<string>(), "a", "Casey", notifications, false).SequenceEqual(["Casey item sold.", "Casey item sold."]),
    "Both captured code 2 notifications must be announced separately.");
Check(AuctionData.ObserveNotifications(notificationSeen, "a", "Casey", notifications, false).SequenceEqual(["Casey item sold."]),
    "Each new code 2 notification must produce a generic character sale message.");
Check(AuctionData.ObserveNotifications(notificationSeen, "a", "Casey", notifications, false).Count == 0,
    "Repeated polls must not replay notifications.");
var markerAuction = JsonNode.Parse("""
{"observed_at":"2026-12-06T16:29:00Z","listings":[],"history":[
  {"observed_at":"2026-12-06T16:28:57Z","source":"AuctionStatusNotification","change":"notification","notification":{"code":2}}
]}
""")!;
Check(!AuctionData.HasUnhandledSale(markerAuction),
    "An old sale notification and an empty newer snapshot must not mark a character.");
markerAuction["listings"]!.AsArray().Add(JsonNode.Parse("""{"observed_status":"sold"}"""));
Check(AuctionData.HasUnhandledSale(markerAuction), "A currently observed sold listing must mark a character.");
markerAuction["listings"]!.AsArray().Clear();
markerAuction["history"]!.AsArray().Add(JsonNode.Parse("""{"observed_at":"2026-12-06T16:29:34Z","source":"AuctionStatusNotification","change":"notification","notification":{"code":2}}"""));
Check(AuctionData.HasUnhandledSale(markerAuction), "A newer sale notification must mark an unverified sale.");
markerAuction["observed_at"] = "2026-12-06T16:30:00Z";
Check(!AuctionData.HasUnhandledSale(markerAuction), "A later empty snapshot must clear an unverified sale marker.");
markerAuction["observed_at"] = "2026-12-06T16:29:34Z";
Check(!AuctionData.HasUnhandledSale(markerAuction), "A notification at the snapshot time must not outlive that snapshot.");
markerAuction["observed_at"] = "0001-01-01T00:00:00Z";
Check(AuctionData.HasUnhandledSale(markerAuction), "A notification must be shown when no auction snapshot has been observed.");
markerAuction["observed_at"] = "invalid";
try
{
    AuctionData.HasUnhandledSale(markerAuction);
    throw new Exception("Invalid snapshot times must be reported.");
}
catch (JsonException) { }
Check(!AuctionData.HasUnhandledSale(null), "A missing auction observation must not mark a character.");
notifications["history"]!.AsArray().Add(JsonNode.Parse("""{"observed_at":"2026-12-06T16:29:36Z","source":"AuctionStatusNotification","change":"notification","notification":{"code":2}}"""));
notifications["history"]!.AsArray().Add(JsonNode.Parse("""{"observed_at":"2026-12-06T16:29:37Z","source":"AuctionStatusNotification","change":"notification","notification":{"code":2}}"""));
Check(AuctionData.ObserveNotifications(notificationSeen, "a", "Casey", notifications, false).SequenceEqual(["Casey item sold.", "Casey item sold."]),
    "Multiple new notifications must each produce an alert.");
var recoveryStarted = DateTimeOffset.Parse("2026-12-14T19:35:00Z");
var recovery = JsonNode.Parse("""
{
  "observed_at":"2026-12-14T19:49:10Z",
  "history":[
    {"observed_at":"2026-12-14T19:36:00Z","source":"AuctionStatusNotification","change":"notification","notification":{"code":2}},
    {"observed_at":"2026-12-14T19:40:00Z","change":"observed","entry":{"observed_status":"listed","listing":{"listing_id":"6"}}},
    {"observed_at":"2026-12-14T19:49:10Z","change":"not_in_snapshot","entry":{"observed_status":"listed","listing":{"listing_id":"7"}}}
  ],
  "listings":[]
}
""")!;
var recoveryArchive = new Archive();
var recoveryBaselines = new HashSet<string>();
var recoveryNotices = new HashSet<string>();
List<string> CheckRecovery()
{
    AuctionData.ObserveAuction(recoveryArchive, recoveryBaselines, "a", "Casey", recovery, [], recoveryStarted);
    return AuctionData.ObserveNotifications(recoveryNotices, "a", "Casey", recovery, baseline: true, startedAt: recoveryStarted);
}
Check(CheckRecovery().SequenceEqual(["Casey item sold."]) && recoveryArchive.Sales.Count == 0,
    "A disappeared listing must never be treated as a sale, and a decoded notice should still alert immediately.");
recovery["observed_at"] = "2026-12-14T19:49:20Z";
recovery["source"] = "AuctionOwnListings";
recovery["listings"]!.AsArray().Add(JsonNode.Parse("""
{"observed_status":"sold","listing":{"listing_id":"6","total_price":"250"},"item":{"info":{"item_name":"Gem","item_id":42}}}
"""));
Check(CheckRecovery().Count == 0 && recoveryArchive.Sales.Count == 1,
    "Opening My Auctions archives newly discovered sold listings silently.");
Check(CheckRecovery().Count == 0, "Repeated snapshots remain silent.");
recovery["history"]!.AsArray().Add(JsonNode.Parse("""
{"observed_at":"2026-12-14T19:49:22Z","source":"AuctionStatusNotification","change":"notification","notification":{"code":2}}
"""));
Check(CheckRecovery().SequenceEqual(["Casey item sold."]),
    "The first refresh after a stream interruption plays a retained sale notification.");
recovery["history"]!.AsArray().Add(JsonNode.Parse("""
{"observed_at":"2026-12-14T19:49:20Z","change":"updated","entry":{"observed_status":"sold","listing":{"listing_id":"6"},"item":{"info":{"item_name":"Gem","item_id":42}}}}
"""));
foreach (string listing in new[] { "8", "9" })
    recovery["history"]!.AsArray().Add(new JsonObject
    {
        ["observed_at"] = "2026-12-14T19:45:00Z", ["change"] = "observed",
        ["entry"] = new JsonObject { ["observed_status"] = "listed", ["listing"] = new JsonObject { ["listing_id"] = listing } }
    });
recovery["observed_at"] = "2026-12-14T19:49:30Z";
recovery["listings"]!.AsArray().Add(JsonNode.Parse("""
{"observed_status":"sold","listing":{"listing_id":"8"},"item":{"info":{"item_name":"Gem","item_id":42}}}
"""));
recovery["listings"]!.AsArray().Add(JsonNode.Parse("""
{"observed_status":"sold","listing":{"listing_id":"9"},"item":{"info":{"item_name":"Gem","item_id":42}}}
"""));
Check(CheckRecovery().Count == 0 && recoveryArchive.Sales.Count == 3,
    "Opening My Auctions after recovery archives all sales without repeating the sale notification.");
Check(AuctionData.ObserveNotifications([], "a", "Casey", recovery,
    baseline: true, startedAt: recoveryStarted.AddHours(1)).Count == 0,
    "Historical sale notifications stay silent when starting a new monitoring session.");
var archive = new Archive();
AuctionData.RecordSales(archive, "a", "Alice", auction);
AuctionData.RecordSales(archive, "a", "Alice", auction);
AuctionData.RecordSales(archive, "b", "Bob", auction);
Check(archive.Sales.Count == 2, "Sales should be deduplicated per character and listing.");
Check(AuctionData.Total(archive.Sales.Values).ToString() == "180000000000000000000", "Totals must support large prices.");
var incomeSales = new List<Sale>
{
    new() { CharacterId = "a", Item = "Gem", TotalPrice = "90000000000000000000", ObservedAt = "2026-12-02T01:00:00Z", Raw = """{"item":{"info":{"item_id":42}}}""" },
    new() { CharacterId = "b", Item = "Gem", TotalPrice = "20", ObservedAt = "2026-12-02T23:00:00Z", Raw = """{"item":{"info":{"item_id":42}}}""" },
    new() { CharacterId = "a", Item = "Other", TotalPrice = "50", ObservedAt = "2026-12-04T00:00:00Z", Raw = """{"item":{"info":{"item_id":43}}}""" },
    new() { CharacterId = "a", Item = "Other", TotalPrice = "5", ObservedAt = "", Raw = """{"item":{"info":{"item_id":43}}}""" },
    new() { CharacterId = "a", Item = "Mystery", TotalPrice = "", ObservedAt = "2026-12-04T01:00:00Z", Raw = "invalid" },
};
var localZone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(-5), "test", "test");
var income = AuctionData.BuildIncomeReport(incomeSales, localZone);
Check(income.Lifetime.ToString() == "90000000000000000075" && income.UnknownPrices == 1 && income.UndatedSales == 1,
    "Lifetime income must retain large known values while reporting unknown prices and dates.");
Check(income.Days.Count == 3 && income.Days[0].Date == new DateOnly(2026, 12, 1) &&
    income.Days[1].Daily == 20 && income.Days[2].Daily == 50 &&
    income.Days[2].Lifetime.ToString() == "90000000000000000070",
    "Daily and cumulative graphs must use local observation dates and exclude undated values.");
Check(income.Items.Count == 3 && income.Items[0].Rank == 1 && income.Items[0].ItemId == "42" &&
    income.Items[0].SoldItems is null && income.Items[1].Total == 55 && income.AverageExcluded == 5 &&
    income.UnknownItemTypes == 1 && income.UnknownQuantities == 5,
    "The leaderboard must report missing quantities without inventing sold units.");
var characterIncome = AuctionData.BuildIncomeReport(incomeSales.Where(sale => sale.CharacterId == "b"), localZone);
Check(characterIncome.Lifetime == 20 && characterIncome.Items.Count == 1 && characterIncome.Days.Count == 1,
    "A character-scoped report must not include another character's sales.");
var variantIncome = AuctionData.BuildIncomeReport([
    new Sale { Item = "First name", TotalPrice = "2", ObservedAt = "2026-12-02T00:00:00Z", Raw = """{"item":{"info":{"item_id":42}}}""" },
    new Sale { Item = "Other name", TotalPrice = "3", ObservedAt = "2026-12-02T00:00:00Z", Raw = """{"item":{"info":{"item_id":42}}}""" }
], TimeZoneInfo.Utc);
Check(variantIncome.Items.Count == 2 && variantIncome.Items[0].Item == "Other name" && variantIncome.Items[0].Total == 3 &&
    variantIncome.Items[1].Item == "First name" && variantIncome.Items[1].Total == 2,
    "Different item names must remain separate even when they share an item ID.");
var scrollIncome = AuctionData.BuildIncomeReport([
    new Sale { Item = "Amnesia Exclusive Enchant Scroll", TotalPrice = "2", ObservedAt = "2026-12-02T00:00:00Z", Raw = """{"item":{"info":{"item_id":62059}}}""" },
    new Sale { Item = "Birch Tree Exclusive Enchant Scroll", TotalPrice = "3", ObservedAt = "2026-12-02T00:00:00Z", Raw = """{"item":{"info":{"item_id":62059}}}""" }
], TimeZoneInfo.Utc);
Check(scrollIncome.Items.Count == 2 && scrollIncome.Items[0].Item == "Birch Tree Exclusive Enchant Scroll" &&
    scrollIncome.Items[1].Item == "Amnesia Exclusive Enchant Scroll",
    "Differently named enchant scrolls must be ranked separately.");
var weightedIncome = AuctionData.BuildIncomeReport([
    new Sale { Item = "Gem", TotalPrice = "300", Raw = """{"item":{"info":{"item_id":42,"amount":2}}}""" },
    new Sale { Item = "Gem", TotalPrice = "100", Raw = """{"item":{"info":{"item_id":42,"amount":4}}}""" },
    new Sale { Item = "Gem", TotalPrice = "75", Raw = """{"item":{"info":{"item_id":42,"amount":0}}}""" },
    new Sale { Item = "Gem", TotalPrice = "10000", PartiallySold = true, PartialSoldQuantity = 4, Raw = """{"item":{"info":{"item_id":42,"amount":10}}}""" },
    new Sale { Item = "Gem", TotalPrice = "50", Raw = """{"item":{"info":{"item_id":42}}}""" },
    new Sale { Item = "Gem", TotalPrice = "", Raw = """{"item":{"info":{"item_id":42,"amount":3}}}""" }
], TimeZoneInfo.Utc);
Check(weightedIncome.Items.Count == 1 && weightedIncome.Items[0].AverageUnitPrice == 68 &&
    weightedIncome.Items[0].SoldItems == 14 && weightedIncome.Items[0].Total == 10525 &&
    weightedIncome.AverageExcluded == 3 && weightedIncome.UnknownQuantities == 1,
    "Sold units must include complete stacks, zero-quantity single items, known partial units, and sales with unknown prices.");
var unresolvedQuantity = AuctionData.BuildIncomeReport([
    new Sale { Item = "Gem", TotalPrice = "1000", PartiallySold = true, Raw = """{"item":{"info":{"item_id":42,"amount":10}}}""" }
], TimeZoneInfo.Utc);
Check(unresolvedQuantity.Items[0].SoldItems is null && unresolvedQuantity.UnknownQuantities == 1,
    "A partial sale without its sold quantity must not count the entire original stack.");
var halfUnit = AuctionData.BuildIncomeReport([
    new Sale { Item = "Gem", TotalPrice = "1", Raw = """{"item":{"info":{"item_id":42,"amount":2}}}""" }
], TimeZoneInfo.Utc);
Check(halfUnit.Items[0].AverageUnitPrice == 1, "Half-gold weighted averages must round up.");
var restored = JsonSerializer.Deserialize<Archive>(JsonSerializer.Serialize(archive))!;
var sessionBaselines = new HashSet<string>();
var baselineArchive = new Archive();
var alreadyExpired = new Listing { CharacterId = "a", ListingId = "expired", Status = "listed", Expires = DateTimeOffset.Parse("2026-12-01T10:00:00Z") };
var now = DateTimeOffset.Parse("2026-12-01T10:00:01Z");
AuctionData.ObserveAuction(baselineArchive, sessionBaselines, "a", "Alice", auction, [alreadyExpired], now);
Check(baselineArchive.Sales.Count == 1 && baselineArchive.AlertedExpiries.Contains("a:expired"),
    "Initial sales and expired listings must be baselined.");
Check(AuctionData.DueExpiries(baselineArchive, [alreadyExpired], now).Count == 0,
    "Past expiries must not alert after the first poll.");
auction["history"]!.AsArray().Add(JsonNode.Parse("""{"change":"notification","observed_at":"2026-12-01T10:02:00Z","notification":{"code":3}}"""));
AuctionData.ObserveAuction(baselineArchive, sessionBaselines, "a", "Alice", auction, [alreadyExpired], now);
auction["history"]!.AsArray().Add(JsonNode.Parse("""{"change":"updated","observed_at":"2026-12-01T10:03:00Z","entry":{"observed_status":"sold","listing":{"listing_id":"6","total_price":"42"},"item":{"info":{"item_name":"Feather"}}}}"""));
AuctionData.ObserveAuction(baselineArchive, sessionBaselines, "a", "Alice", auction, [alreadyExpired], now);
Check(baselineArchive.Sales["a:6"].Item == "Feather" &&
    AuctionData.ObserveNotifications(notificationSeen, "a", "Alice", auction, false).Count == 0,
    "Sold listings must be archived without triggering alerts.");
auction["history"]!.AsArray().Add(JsonNode.Parse("""{"change":"not_in_snapshot","observed_at":"2026-12-01T10:04:00Z","entry":{"observed_status":"sold","listing":{"listing_id":"8","total_price":"15"},"item":{"info":{"item_name":"Old sale"}}}}"""));
AuctionData.ObserveAuction(baselineArchive, sessionBaselines, "a", "Alice", auction, [alreadyExpired], now);
Check(baselineArchive.Sales.ContainsKey("a:8"), "A missing previously-sold listing must be archived.");
var restarted = JsonSerializer.Deserialize<Archive>(JsonSerializer.Serialize(baselineArchive))!;
AuctionData.ObserveAuction(restarted, new HashSet<string>(), "a", "Alice", auction, [alreadyExpired], now);
var emptyBaseline = new HashSet<string>();
AuctionData.ObserveAuction(new Archive(), emptyBaseline, "c", "Carol", null, [], now);
Check(emptyBaseline.Contains("c"), "A successful empty observation must establish a session baseline.");

var partialArchive = new Archive();
var partialBaselines = new HashSet<string>();
var partialAuction = JsonNode.Parse("""{"history":[],"listings":[]}""")!;
AuctionData.ObserveAuction(partialArchive, partialBaselines, "a", "Alice", partialAuction, [], now);
partialAuction["history"]!.AsArray().Add(JsonNode.Parse("""{"change":"updated","entry":{"observed_status":"sold","listing":{"listing_id":"10","item_entity_id":"100","unit_price":"100"},"item":{"info":{"item_id":42,"item_name":"Gem","amount":50}}}}"""));
AuctionData.ObserveAuction(partialArchive, partialBaselines, "a", "Alice", partialAuction, [], now);
Check(!partialArchive.Sales["a:10"].PartiallySold, "Unresolved partial status must not be guessed.");
partialAuction["history"]!.AsArray().Add(JsonNode.Parse("""{"change":"observed","entry":{"observed_status":"listed","listing":{"listing_id":"11","unknown_6":"10","unknown_5":46,"item_entity_id":"100","unit_price":"100"},"item":{"info":{"item_id":42,"item_name":"Gem","amount":4}}}}"""));
AuctionData.ObserveAuction(partialArchive, partialBaselines, "a", "Alice", partialAuction, [], now);
Check(partialArchive.Sales["a:10"].PartiallySold && partialArchive.Sales["a:10"].PartialSoldQuantity == 46 &&
    AuctionData.ObserveNotifications(notificationSeen, "a", "Alice", partialAuction, false).Count == 0,
    "A linked remainder must record its sold quantity without triggering an alert.");
var partialIncome = AuctionData.BuildIncomeReport(partialArchive.Sales.Values, TimeZoneInfo.Utc);
Check(partialIncome.Items[0].SoldItems == 46 && partialIncome.UnknownQuantities == 0,
    "The leaderboard must count the confirmed partial quantity, not the original stack.");
var legacyPartial = JsonSerializer.Deserialize<Archive>(JsonSerializer.Serialize(partialArchive))!;
legacyPartial.Sales["a:10"].PartialSoldQuantity = null;
AuctionData.ObserveAuction(legacyPartial, new HashSet<string>(), "a", "Alice", partialAuction, [], now);
Check(legacyPartial.Sales["a:10"].PartialSoldQuantity == 46 &&
    JsonSerializer.Deserialize<Archive>(JsonSerializer.Serialize(legacyPartial))!.Sales["a:10"].PartialSoldQuantity == 46,
    "Previously marked partial sales must recover and persist quantities when remainder evidence is available.");
var completedPartial = partialAuction.DeepClone();
completedPartial["history"]!.AsArray().Add(JsonNode.Parse("""{"change":"updated","entry":{"observed_status":"sold","listing":{"listing_id":"11","item_entity_id":"100","unit_price":"100"},"item":{"info":{"item_id":42,"item_name":"Gem","amount":4}}}}"""));
AuctionData.ObserveAuction(partialArchive, partialBaselines, "a", "Alice", completedPartial, [], now);
AuctionData.ObserveAuction(partialArchive, partialBaselines, "a", "Alice", completedPartial, [], now);
Check(AuctionData.BuildIncomeReport(partialArchive.Sales.Values, TimeZoneInfo.Utc).Items[0].SoldItems == 50,
    "A later sale of the remainder must add only its own units, without counting duplicate observations.");
var togetherArchive = new Archive();
var togetherBaselines = new HashSet<string> { "a" };
AuctionData.ObserveAuction(togetherArchive, togetherBaselines, "a", "Alice", partialAuction, [], now);
Check(togetherArchive.Sales["a:10"].PartiallySold, "Sold and remainder observations in one poll must update history.");
var invalidAuction = partialAuction.DeepClone();
invalidAuction["history"]![1]!["entry"]!["listing"]!["unknown_5"] = 45;
var invalidArchive = new Archive();
AuctionData.ObserveAuction(invalidArchive, new HashSet<string> { "a" }, "a", "Alice", invalidAuction, [], now);
Check(!invalidArchive.Sales["a:10"].PartiallySold, "Inconsistent remainder quantities must not be labelled partial.");
var oldSessionArchive = new Archive();
var oldSessionBaselines = new HashSet<string>();
var soldOnly = partialAuction.DeepClone();
soldOnly["history"]!.AsArray().RemoveAt(1);
AuctionData.ObserveAuction(oldSessionArchive, oldSessionBaselines, "a", "Alice", soldOnly, [], now);
AuctionData.ObserveAuction(oldSessionArchive, oldSessionBaselines, "a", "Alice", partialAuction, [], now);
Check(oldSessionArchive.Sales["a:10"].PartiallySold, "Later evidence for a baselined sale must be saved.");

var rows = new List<Listing>
{
    new() { CharacterId = "a", ListingId = "1", ItemId = "42", ComparisonKey = "item:42", UnitPrice = "10", Status = "listed", Expires = DateTimeOffset.Parse("2026-12-01T10:00:00Z") },
    new() { CharacterId = "b", ListingId = "2", ItemId = "42", ComparisonKey = "item:42", UnitPrice = "20", Status = "listed" },
    new() { CharacterId = "a", ListingId = "3", ItemId = "42", ComparisonKey = "item:42", UnitPrice = "5", Status = "sold" },
    new() { CharacterId = "b", ListingId = "4", ItemId = "", UnitPrice = "1", Status = "listed" }
};
AuctionData.CompareListings(rows);
Check(rows[0].Comparison == "Undercutting another character", "Cheaper listing should be identified.");
Check(rows[1].Comparison == "Undercut by another character", "More expensive listing should be identified.");
Check(rows[2].Comparison == "" && rows[3].Comparison == "", "Sold and unidentified items must not be compared.");
var ownListings = new List<Listing>
{
    new() { CharacterId = "a", ListingId = "1", ComparisonKey = "item:42", UnitPrice = "10", Status = "listed" },
    new() { CharacterId = "a", ListingId = "2", ComparisonKey = "item:42", UnitPrice = "20", Status = "listed" },
    new() { CharacterId = "a", ListingId = "3", ComparisonKey = "item:42", UnitPrice = "20", Status = "sold" }
};
AuctionData.CompareListings(ownListings);
Check(ownListings[0].Comparison == "Undercutting your own listing" && ownListings[1].Comparison == "Undercut by your own listing" &&
    ownListings[2].Comparison == "", "Listings of the same character must compare and identify which one undercuts the other.");
var variants = new List<Listing>();
Listing Parse(string character, string item, string price) => AuctionData.ParseListing(character, character,
    JsonNode.Parse($$"""{"listing":{"listing_id":"1","unit_price":"{{price}}"},"observed_status":"listed","item":{{item}}}""")!, "");
var manual = Parse("a", """{"info":{"item_id":64581,"item_name":"Blacksmith Manual"},"metadata":{"FORMID":"20257"}}""", "10");
var pattern = Parse("b", """{"info":{"item_id":60000,"item_name":"Sewing Pattern"},"metadata_2":{"FORMID":"488"}}""", "20");
Check(manual.Item == "Blacksmith Manual - Thames Plate Armor", "Blacksmith manuals must display the form's English name.");
Check(pattern.Item == "Sewing Pattern - Ceann Bliana Scholar's Shoes", "Sewing patterns must display the form's English name.");
var otherManual = Parse("b", """{"info":{"item_id":64581,"item_name":"Blacksmith Manual"},"metadata":{"FORMID":"20368"}}""", "5");
var matchingManual = Parse("b", """{"info":{"item_id":64581,"item_name":"Blacksmith Manual"},"metadata":{"FORMID":"20257"}}""", "20");
var unknownManual = Parse("c", """{"info":{"item_id":64581,"item_name":"Blacksmith Manual"}}""", "1");
AuctionData.CompareListings([manual, otherManual, matchingManual, unknownManual]);
Check(manual.Comparison == "Undercutting another character" && matchingManual.Comparison == "Undercut by another character" &&
    otherManual.Comparison == "" && unknownManual.Comparison == "", "Manual comparisons must use rendered names and exclude unresolved forms.");
Check(Parse("a", """{"info":{"item_id":64581,"item_name":"Blacksmith Manual"},"metadata":{"FORMID":"65000"}}""", "10").Item == "Blacksmith Manual - Form #65000",
    "Unknown form IDs must be shown without guessing a name.");
Check(Parse("a", """{"info":{"item_id":64581,"item_name":"Blacksmith Manual"},"metadata":{"FORMID":"20257"},"metadata_2":{"FORMID":"20368"}}""", "10").Item == "Blacksmith Manual",
    "Conflicting form IDs must not produce a guessed name.");
var oldManualSale = JsonNode.Parse("""{"listings":[{"observed_status":"sold","listing":{"listing_id":"12"},"item":{"info":{"item_id":64581,"item_name":"Blacksmith Manual"}}}]}""")!;
AuctionData.RecordSales(archive, "a", "Alice", oldManualSale);
oldManualSale["listings"]![0]!["item"]!["metadata"] = JsonNode.Parse("""{"FORMID":"20257"}""");
AuctionData.RecordSales(archive, "a", "Alice", oldManualSale);
Check(archive.Sales["a:12"].Item == "Blacksmith Manual - Thames Plate Armor", "Archived generic manual names must be updated when form data becomes available.");
variants.Add(Parse("a", """{"info":{"item_id":62005,"item_name":"Example Enchant Scroll","amount":0},"metadata":{"ENSFIX":"30921"}}""", "10"));
variants.Add(Parse("b", """{"info":{"item_id":62005,"item_name":"Example Enchant Scroll","amount":0},"metadata_2":{"ENSFIX":"30921"}}""", "20"));
variants.Add(Parse("b", """{"info":{"item_id":62005,"item_name":"Other Enchant Scroll","amount":0},"metadata":{"ENSFIX":"31688"}}""", "5"));
variants.Add(Parse("b", """{"info":{"item_id":62005,"item_name":"Enchant Scroll","amount":0}}""", "5"));
variants.Add(Parse("b", """{"info":{"item_id":62005,"item_name":"Enchant Scroll","amount":0},"metadata":{"ENPFIX":"30921"}}""", "5"));
variants.Add(Parse("b", """{"info":{"item_id":62005,"item_name":"Enchant Scroll","amount":0},"metadata":{"ENSFIX":"30921"},"metadata_2":{"ENSFIX":"31688"}}""", "5"));
AuctionData.CompareListings(variants);
Check(variants[0].Quantity == "1" && variants[0].Raw.Contains("\"amount\": 0"), "Unstackable quantity must display as one without changing raw data.");
Check(variants[0].Comparison == "Undercutting another character" && variants[1].Comparison == "Undercut by another character", "Matching suffix scrolls must be compared.");
Check(variants.Skip(2).All(x => x.Comparison == ""), "Different, missing, or opposite-slot enchants must not be compared.");
var stack = Parse("a", """{"info":{"item_id":42,"item_name":"Gem","amount":50}}""", "10");
var amulets = new List<Listing>
{
    Parse("a", """{"info":{"item_id":5160381,"item_name":"Samhain's Record Amulet"},"metadata":{"MIETBI":"27","MIETBV":"22"}}""", "10"),
    Parse("b", """{"info":{"item_id":5160381,"item_name":"Samhain's Record Amulet"},"metadata_2":{"MIETBI":"27","MIETBV":"30"}}""", "20"),
    Parse("c", """{"info":{"item_id":5160381,"item_name":"Samhain's Record Amulet"},"metadata":{"MIETBI":"35","MIETBV":"22"}}""", "5"),
    Parse("d", """{"info":{"item_id":5160381,"item_name":"Samhain's Record Amulet"}}""", "5"),
    Parse("e", """{"info":{"item_id":5160381,"item_name":"Samhain's Record Amulet"},"metadata":{"MIETBI":"27"},"metadata_2":{"MIETBI":"35"}}""", "5")
};
AuctionData.CompareListings(amulets);
Check(amulets[0].Comparison == "Undercutting another character" && amulets[1].Comparison == "Undercut by another character" &&
    amulets.Skip(2).All(x => x.Comparison == ""), "Amulets must be compared only when their unique stat types match.");
Check(stack.Quantity == "50", "Stack quantities must remain unchanged.");
Check(Parse("a", """{"info":{"item_id":42,"item_name":"Gem"}}""", "10").Quantity == "", "Missing quantities must stay unknown.");
var equipment = Parse("a", """{"info":{"item_id":123,"item_name":"Sword","amount":0,"category":"/equip/weapon/"},"options":{"enchant_prefix":11,"enchant_prefix_name":"Sharp","enchant_suffix":12,"enchant_suffix_name":"Power"}}""", "10");
Check(equipment.Item == "Sharp Sword Power", "Equipment enchant names must be shown.");
var otherEquipment = Parse("b", """{"info":{"item_id":123,"item_name":"Sword","category":"/equip/weapon/"},"options":{"enchant_prefix":11,"enchant_suffix":13}}""", "5");
AuctionData.CompareListings([equipment, otherEquipment]);
Check(equipment.Comparison == "" && otherEquipment.Comparison == "", "Different equipment enchants must not be compared.");
var reforge = Parse("b", """{"info":{"item_id":42,"item_name":"Gem"},"options":{"enchant_prefix":0,"enchant_suffix":0},"upgrades":[{"type":7,"reforge_id":2306302}]}""", "5");
var plainOther = Parse("c", """{"info":{"item_id":42,"item_name":"Gem"},"options":{"enchant_prefix":0,"enchant_suffix":0},"upgrades":[{"type":1}]}""", "20");
AuctionData.CompareListings([stack, reforge, plainOther]);
Check(reforge.Comparison == "" && stack.Comparison == "Undercutting another character" &&
    plainOther.Comparison == "Undercut by another character", "Reforged items must be skipped without excluding non-reforge upgrades.");
var echo = Parse("b", """{"info":{"item_id":42,"item_name":"Blue Echostone","category":"/item/echostone/"},"options":{"enchant_prefix":0,"enchant_suffix":0},"upgrades":[{"type":8}]}""", "5");
Check(echo.ComparisonKey == "", "Echostone awakenings must be excluded from comparisons.");
var oldScrollSale = JsonNode.Parse("""{"listings":[{"observed_status":"sold","listing":{"listing_id":"7","total_price":"20"},"item":{"info":{"item_id":62005,"item_name":"Enchant Scroll"}}}]}""")!;
AuctionData.RecordSales(archive, "a", "Alice", oldScrollSale);
oldScrollSale["listings"]![0]!["item"]!["info"]!["item_name"] = "Example Enchant Scroll";
AuctionData.RecordSales(archive, "a", "Alice", oldScrollSale);
Check(archive.Sales["a:7"].Item == "Example Enchant Scroll", "Existing archived sales should gain newly resolved scroll names.");
var due = AuctionData.DueExpiries(restored, rows, DateTimeOffset.Parse("2026-12-01T10:00:01Z"));
Check(due.Count == 1 && due[0].ListingId == "1", "Only listed entries with elapsed known deadlines should alert.");
restored.AlertedExpiries.Add("a:1");
restored = JsonSerializer.Deserialize<Archive>(JsonSerializer.Serialize(restored))!;
Check(AuctionData.DueExpiries(restored, rows, DateTimeOffset.Parse("2026-12-01T10:00:01Z")).Count == 0, "Expiry deduplication must survive restart.");
var expiredObserved = new Listing { CharacterId = "a", ListingId = "observed-expired", Status = "expired" };
Check(AuctionData.DueExpiries(restored, [expiredObserved], now).Count == 1 && expiredObserved.Remaining == "Expired" &&
    AuctionData.HasExpiredListing([expiredObserved], now),
    "An observed expired listing must show its status and be eligible for an expiry alert even without a deadline.");
var orbItem = JsonNode.Parse("""{"info":{"item_id":5120169,"category":"/item/expiring/dungeon_pass/"},"options":{"unknown":{"+68":"0x693DA110"}}}""")!;
var couponItem = JsonNode.Parse("""{"info":{"item_id":5600012,"category":"/usable/expiring/"},"options":{"unknown":{"+68":"0x6945057F"}}}""")!;
var orbDeadline = AuctionData.ItemDeadline(orbItem, "America/Los_Angeles").Deadline;
var couponDeadline = AuctionData.ItemDeadline(couponItem, "America/Los_Angeles").Deadline;
Check(orbDeadline == DateTimeOffset.Parse("2026-12-14T01:23:28Z") &&
    couponDeadline == DateTimeOffset.Parse("2026-12-19T15:57:51Z"),
    "Captured orb and coupon item deadlines must match the in-game countdowns.");
Check(AuctionData.ItemDeadline(orbItem, "").Deadline is null &&
    AuctionData.ItemDeadline(orbItem, "invalid-timezone").Deadline is null,
    "Missing or invalid server timezones must not produce an item deadline.");
var noExpiryItem = orbItem.DeepClone();
noExpiryItem["info"]!["category"] = "/item/ordinary/";
Check(AuctionData.ItemDeadline(noExpiryItem, "America/Los_Angeles").Deadline is null,
    "Ordinary items must not be interpreted as expiring.");
orbItem["options"]!["unknown"]!["+68"] = "0xFFFFFFFF";
Check(AuctionData.ItemDeadline(orbItem, "America/Los_Angeles").Deadline is null,
    "An unavailable expiry value must not produce a deadline.");
var itemArchive = new Archive();
var itemRows = new[]
{
    new Listing { CharacterId = "a", ListingId = "1", Status = "listed", ItemExpires = now.AddHours(24) },
    new Listing { CharacterId = "b", ListingId = "1", Status = "listed", ItemExpires = now.AddHours(23) },
    new Listing { CharacterId = "a", ListingId = "2", Status = "sold", ItemExpires = now.AddHours(1) },
    new Listing { CharacterId = "a", ListingId = "3", Status = "listed", Expires = now.AddHours(1) }
};
Check(AuctionData.DueItemExpiries(itemArchive, itemRows, now).Select(x => x.CharacterId).SequenceEqual(["b"]),
    "Item alerts must use the item deadline, only listed entries, and strictly less than 24 hours.");
Check(AuctionData.DueItemExpiries(itemArchive, itemRows, now.AddTicks(1)).Count == 2,
    "The alert must become due immediately after the 24-hour boundary.");
itemArchive.AlertedItemExpiries.Add("b:1");
itemArchive = JsonSerializer.Deserialize<Archive>(JsonSerializer.Serialize(itemArchive))!;
Check(AuctionData.DueItemExpiries(itemArchive, itemRows, now).Count == 0,
    "Item alerts must be deduplicated per character and listing across restarts.");
foreach (var status in new[] { "listed", "expired" })
    Check(AuctionData.ExpiryMessage([new Listing { Character = "Alice", Item = "Gem", Status = status }])
        == "Alice listing expired.", "Single listing expiry speech must omit the item name.");
Check(AuctionData.ExpiryMessage(new[]
{
    new Listing { CharacterId = "a", Character = "Alice", Item = "Gem", Status = "expired" },
    new Listing { CharacterId = "a", Character = "Alice", Item = "Feather", Status = "listed" },
    new Listing { CharacterId = "b", Character = "Bob", Item = "Gem", Status = "expired" }
}) == "3 auction listings reached expiry across Alice, Bob.",
    "A cross-character expiry alert must group all listings from the same character.");
var lookahead = new[]
{
    new Listing { CharacterId = "a", ListingId = "51", Status = "listed", Expires = now.AddMinutes(4) },
    new Listing { CharacterId = "b", ListingId = "52", Status = "listed", Expires = now.AddMinutes(5) },
    new Listing { CharacterId = "c", ListingId = "53", Status = "listed", Expires = now.AddMinutes(5).AddSeconds(1) }
};
Check(AuctionData.HasUpcomingListingExpiry(new Archive(), lookahead, now.AddMinutes(4), now),
    "A listing from another character at the five-minute boundary must hold the batch.");
Check(!AuctionData.HasUpcomingListingExpiry(new Archive(), lookahead, now.AddMinutes(5), now),
    "A listing beyond the original five-minute window must not extend it.");
Check(!AuctionData.HasUpcomingListingExpiry(new Archive { AlertedExpiries = ["b:52"] }, lookahead, now.AddMinutes(4), now),
    "An already alerted listing must not hold the batch.");
var accountArchive = new Archive
{
    Sales = new()
    {
        ["main:52"] = new() { CharacterId = "main", ListingId = "52", ObservedAt = "2026-12-10T08:00:00Z" },
        ["alt:52"] = new() { CharacterId = "alt", ListingId = "52", ObservedAt = "2026-12-10T07:00:00Z", PartiallySold = true, PartialSoldQuantity = 2 },
        ["alt:53"] = new() { CharacterId = "alt", ListingId = "53" },
        ["other:52"] = new() { CharacterId = "other", ListingId = "52" }
    },
    AlertedExpiries = ["alt:52"], AlertedItemExpiries = ["alt:53"], BaselineCharacters = ["alt"]
};
AuctionData.MoveAccountArchive(accountArchive, "main", "Casey", new HashSet<string> { "alt" });
Check(accountArchive.Sales.Count == 3 && accountArchive.Sales["main:52"].PartialSoldQuantity == 2 &&
    accountArchive.Sales["main:52"].ObservedAt == "2026-12-10T07:00:00Z" &&
    accountArchive.Sales["main:53"].Character == "Casey" && accountArchive.Sales.ContainsKey("other:52") &&
    accountArchive.AlertedExpiries.SetEquals(["main:52"]) && accountArchive.AlertedItemExpiries.SetEquals(["main:53"]) &&
    accountArchive.BaselineCharacters.SetEquals(["main"]),
    "Moving an alt archive under its main must deduplicate account listings and keep sale and alert history.");
var flashyPalette = new Dictionary<byte, string> { [0x45] = "#00CCFF", [0x33] = "#0033FF" };
var starClock = new FlashyDyeClock(1);
var starSlot = starClock.Assign("#69503345", flashyPalette)!;
uint[] starColors = [0x00C3FF, 0x0062FF, 0x0076FF, 0x00AFFF, 0x003CFF, 0x009DFF, 0x0089FF, 0x0050FF, 0x00C3FF];
for (int frame = 0; frame < starColors.Length; frame++)
{
    starClock.Update((uint)(frame * 198));
    Check(starSlot.Color == starColors[frame], $"Celtic Throwing Star dye differs at frame {frame}.");
}

var randomClock = new FlashyDyeClock(241);
var toggleSlot = randomClock.Assign("#79503345", flashyPalette)!;
var randomSlot = randomClock.Assign("#89503345", flashyPalette)!;
(uint Time, uint Toggle, uint Random)[] randomColors =
[
    (0, 0x00CCFF, 0x0033FF), (197, 0x00CCFF, 0x0033FF), (198, 0x00CCFF, 0x005AFF),
    (396, 0x0033FF, 0x0050FF), (990, 0x00CCFF, 0x00C3FF),
];
foreach (var frame in randomColors)
{
    randomClock.Update(frame.Time);
    Check(toggleSlot.Color == frame.Toggle && randomSlot.Color == frame.Random, $"UCRT dye order differs at {frame.Time} ms.");
}

byte[] DdsFixture(int width, int height)
{
    var bytes = new byte[128 + width * height * 4];
    void Word(int offset, uint value) => System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset, 4), value);
    Word(0, 0x20534444); Word(4, 124); Word(12, (uint)height); Word(16, (uint)width);
    Word(80, 0x40); Word(88, 32);
    Word(92, 0x00FF0000); Word(96, 0x0000FF00); Word(100, 0x000000FF); Word(104, 0xFF000000);
    return bytes;
}
var bakedFixture = DdsFixture(2, 2);
new byte[] { 57, 32, 180, 255 }.CopyTo(bakedFixture, 128 + 12);
var bakedIcon = ItemIconRenderer.Render(bakedFixture, "1,1,0,false,false", ["#0000FF00"]);
Check(bakedIcon is { Width: 1, Height: 1 } && bakedIcon.Bgra.SequenceEqual(new byte[] { 57, 32, 180, 255 }),
    "Baked icon colors must survive DDS decode and visible-bound cropping.");

var atlasFixture = DdsFixture(72, 24);
new byte[] { 128, 128, 128, 255 }.CopyTo(atlasFixture, 128);
new byte[] { 128, 128, 128, 255 }.CopyTo(atlasFixture, 128 + 49 * 4);
var atlas = ItemIconRenderer.Render(atlasFixture, "1,1,5,true,false", ["#00FF0000", "#0000FF00", "#000000FF"]);
Check(atlas is { Width: 24, Height: 24 } && atlas.Bgra[2] > atlas.Bgra[0] &&
    atlas.Bgra[4] > atlas.Bgra[5] && atlas.Bgra[4] > atlas.Bgra[6] && atlas.Bgra[7] == 255,
    "Sparse dye pages must use their absolute atlas position and captured color channel.");

var overlayFixture = DdsFixture(128, 32);
new byte[] { 128, 128, 128, 255 }.CopyTo(overlayFixture, 128 + 8 * 4);
new byte[] { 40, 180, 20, 255 }.CopyTo(overlayFixture, 128 + 72 * 4);
var layered = ItemIconRenderer.Render(overlayFixture, "1,1,1,false,false", ["#00FF0000", "", "", "#00FF0000"], drawMask: 0x7f);
Check(layered is { Width: 24, Height: 24 } && layered.Bgra.Take(4).SequenceEqual(new byte[] {40, 180, 20, 255}) &&
    layered.Bgra[8 * 4 + 2] > layered.Bgra[8 * 4],
    "Baked layers in undeclared pages must composite at their tile offsets and keep their original color.");
var threeLayerIcon = ItemIconRenderer.Render(overlayFixture, "1,1,1,false,false", ["#009BCCF5"], drawMask: 0x07);
Check(threeLayerIcon is { Width: 24, Height: 24 } && threeLayerIcon.Bgra[3] == 0 &&
    threeLayerIcon.Bgra[8 * 4 + 3] == 255, "A confirmed three-layer draw skips opaque artwork on tile four.");

var singleLayerFixture = DdsFixture(32, 64);
new byte[] {132, 156, 173, 255}.CopyTo(singleLayerFixture, 128);
var singleLayer = ItemIconRenderer.Render(singleLayerFixture, "1,2,7,false,false",
    ["#009BCCF5", "#00808080", "#00808080"], drawMask: 0x07);
Check(singleLayer is not null && singleLayer.Bgra.SequenceEqual(new byte[] {253, 255, 245, 255}),
    "A single drawn tile uses the first slot tint even when its pixels already contain color.");

var grayGear = DdsFixture(2, 2);
new byte[] { 128, 128, 128, 255 }.CopyTo(grayGear, 128);
var dyedGear = ItemIconRenderer.Render(grayGear, "2,1,1,false,false", ["#00003B7F"]);
var copper = ItemIconRenderer.Render(grayGear, "2,1,1,false,false", ["#00CE6948"]);
Check(copper is not null && copper.Bgra.SequenceEqual(new byte[] {73,105,207,255}),
    "The inventory combiner doubles the biased sum after the CPU truncates each dye channel.");
var dyedMaterial = ItemIconRenderer.Render(grayGear, "2,1,1,false,false", ["#00922200"]);
var grayMaterial = ItemIconRenderer.Render(grayGear, "2,1,0,false,false", []);
var defaultMaterial = ItemIconRenderer.Render(grayGear, "2,1,1,false,false", [], defaultColors: ["#00922200"]);
Check(dyedGear is not null && dyedGear.Bgra[0] > dyedGear.Bgra[2] &&
    dyedMaterial is not null && dyedMaterial.Bgra[2] > dyedMaterial.Bgra[0] &&
    defaultMaterial is not null && defaultMaterial.Bgra.SequenceEqual(dyedMaterial.Bgra) &&
    grayMaterial is not null && grayMaterial.Bgra[0] == grayMaterial.Bgra[2],
    "Declared grayscale channels use observed or catalog dyes and unmarked sprites keep their original colors.");

var cappedFixture = DdsFixture(1, 1)[..130];
System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(cappedFixture.AsSpan(88), 16);
System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(cappedFixture.AsSpan(92), 0x7C00);
System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(cappedFixture.AsSpan(96), 0x03E0);
System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(cappedFixture.AsSpan(100), 0x001F);
System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(cappedFixture.AsSpan(104), 0x8000);
System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(cappedFixture.AsSpan(128), 0x8000 | (23 << 10) | (12 << 5) | 3);
var uncoloredIcon = ItemIconRenderer.Render(cappedFixture, "1,1,0,false,false", []);
Check(uncoloredIcon is not null && uncoloredIcon.Bgra.SequenceEqual(new byte[] {25,99,189,255}),
    "Undeclared artwork retains its decoded colors without a highlight boost.");

var neutralTint = ItemIconRenderer.Render(cappedFixture, "1,1,1,false,false", ["#00808080"]);
Check(neutralTint is not null && neutralTint.Bgra.SequenceEqual(new byte[] {0,71,251,255}),
    "A declared neutral tint still runs the inventory combiner instead of standalone highlight restoration.");

var threeNeutralTints = ItemIconRenderer.Render(cappedFixture, "2,1,7,false,false",
    ["#00808080", "#00808080", "#00808080"]);
Check(threeNeutralTints is not null && neutralTint is not null &&
    threeNeutralTints.Bgra.SequenceEqual(neutralTint.Bgra),
    "Multiple neutral dye slots on a single sprite must use the same combiner as one neutral slot.");

var echoTint = ItemIconRenderer.Render(cappedFixture, "1,1,1,false,true", ["#00808080"]);
Check(echoTint is not null && neutralTint is not null && echoTint.Bgra.SequenceEqual(neutralTint.Bgra),
    "A neutral Echostone uses the shared inventory combiner and keeps its original color balance.");

var dyed16Bit = (byte[])cappedFixture.Clone();
System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(dyed16Bit.AsSpan(128), 0x8000 | (15 << 10) | (15 << 5) | 15);
var dyed32Bit = DdsFixture(1, 1);
new byte[] {123, 123, 123, 255}.CopyTo(dyed32Bit, 128);
var copper16Bit = ItemIconRenderer.Render(dyed16Bit, "1,1,1,false,false", ["#00CE6948"]);
var copper32Bit = ItemIconRenderer.Render(dyed32Bit, "1,1,1,false,false", ["#00CE6948"]);
Check(copper16Bit is not null && copper32Bit is not null && copper16Bit.Bgra.SequenceEqual(copper32Bit.Bgra),
    "Captured tint must keep its shading without a second boost from baked-art highlight restoration.");

var coloredLeaderboard = AuctionData.BuildIncomeReport([
    new Sale { Item = "Scroll", TotalPrice = "9", ObservedAt = "2026-12-10T03:00:00Z",
        Raw = """{"item":{"info":{"item_id":5550003,"amount":1}}}""" },
    new Sale { Item = "Scroll", TotalPrice = "8", ObservedAt = "2026-12-10T02:00:00Z",
        Raw = """{"item":{"info":{"item_id":5550003,"amount":1,"category":"/item/setitemupgrade/","colors":["#00FFD800"]}}}""" },
    new Sale { Item = "Scroll", TotalPrice = "7", ObservedAt = "2026-12-10T01:00:00Z",
        Raw = """{"item":{"info":{"item_id":5550003,"amount":1,"category":"/item/setitemupgrade/","colors":["#00665544"]}}}""" }
], TimeZoneInfo.Utc).Items.Single();
Check(coloredLeaderboard.IconColors == "#00FFD800" && coloredLeaderboard.IconCategory == "/item/setitemupgrade/" &&
    coloredLeaderboard.Total == 24 && coloredLeaderboard.SoldItems == 3,
    "Leaderboard icon colors come from the latest sale that recorded them without splitting item totals.");

Console.WriteLine("Auction tracking checks passed.");

using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
int port = ((IPEndPoint)listener.Client.LocalEndPoint!).Port;
var scan = Discovery.Scan("test", IPAddress.Loopback, IPAddress.Loopback, port);
var request = await listener.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));
Check(Encoding.ASCII.GetString(request.Buffer) == "AIRGETLAM_DISCOVER_V2", "Discovery must send the Airgetlam v2 probe.");
await listener.SendAsync(Encoding.ASCII.GetBytes("AIRGETLAM_SERVICE_V2 4321"), request.RemoteEndPoint);
await listener.SendAsync(Encoding.ASCII.GetBytes("AIRGETLAM_SERVICE_V2 4321"), request.RemoteEndPoint);
await listener.SendAsync(Encoding.ASCII.GetBytes("AIRGETLAM_SERVICE_V2 0"), request.RemoteEndPoint);
await listener.SendAsync(Encoding.ASCII.GetBytes("invalid"), request.RemoteEndPoint);
var found = await scan;
Check(found.Errors.Count == 0 && found.Addresses.Count == 1 && found.Addresses[0] == new Uri("http://127.0.0.1:4321/"),
    "Discovery must reject invalid replies and deduplicate valid services.");
Console.WriteLine("LAN discovery checks passed.");

if (args.Contains("--live-discovery"))
{
    var live = await Discovery.FindAsync();
    Check(live.Addresses.Count > 0, "Live Airgetlam not found: " + string.Join("; ", live.Errors));
    Console.WriteLine("Live Airgetlam discovery: " + string.Join(", ", live.Addresses));
}
