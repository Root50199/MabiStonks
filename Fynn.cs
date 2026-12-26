using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace TuanTimer;

internal sealed partial class MainWindow
{
    private readonly DataGrid fynnGrid = CreateGrid();
    private readonly TabItem fynnTab = new() { Header = "Fynn" };
    private readonly TextBlock fynnSummary = new() { Margin = new Thickness(6), TextWrapping = TextWrapping.Wrap };

    private readonly HarvestReminder harvest = new();
    private readonly ComboBox fynnMode = ModeBox();
    private readonly TextBlock fynnSound = new() { Margin = new Thickness(4), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock harvestStatus = new() { Margin = new Thickness(4), TextWrapping = TextWrapping.Wrap };
    private DateTimeOffset nextHarvestCheck;
    private bool checkingHarvest;

    private void AddHarvestControls(Panel parent)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 4) };
        row.Children.Add(new TextBlock { Text = "Fynn cage ready", Width = 190, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(fynnMode);
        row.Children.Add(fynnSound);
        row.Children.Add(Button("Choose / import sound...", () =>
        {
            var gallery = new SoundGalleryWindow(Path.Combine(directory, "SoundGallery"), settings.FynnSound) { Owner = this };
            if (gallery.ShowDialog() != true) return;
            settings.FynnSound = gallery.SelectedSound;
            ShowSoundNames();
            SaveSettings();
            nextHarvestCheck = default;
        }));
        row.Children.Add(Button("Test", () => PlayAlert(settings.FynnAlert, settings.FynnSound, "A Fynn cage is ready to harvest.")));
        parent.Children.Add(row);
        AddSoundVolume(parent, "Fynn", "Fynn", settings.FynnVolume, value => settings.FynnVolume = value);
        var repeat = new WrapPanel();
        settings.FynnMinutes = Math.Clamp(settings.FynnMinutes, 1, 1440);
        var minutes = new TextBox { Text = settings.FynnMinutes.ToString(), Width = 62, MaxLength = 4,
            Margin = new Thickness(6, 0, 6, 0), Padding = new Thickness(5, 3, 5, 3), ToolTip = "1 to 1440 minutes" };
        System.Windows.Automation.AutomationProperties.SetName(minutes, "Harvest reminder interval in minutes");
        void CommitInterval()
        {
            if (int.TryParse(minutes.Text, out var value) && value is >= 1 and <= 1440 && value != settings.FynnMinutes)
            {
                settings.FynnMinutes = value;
                nextHarvestCheck = default;
                SaveSettings();
            }
            minutes.Text = settings.FynnMinutes.ToString();
        }
        minutes.LostKeyboardFocus += (_, _) => CommitInterval();
        minutes.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) CommitInterval(); };
        repeat.Children.Add(new TextBlock { Text = "Repeat every", Margin = new Thickness(4) });
        repeat.Children.Add(minutes);
        repeat.Children.Add(new TextBlock { Text = "minutes while any cage is ready. Reminders pause in combat.", Margin = new Thickness(4) });
        var onlineOnly = new CheckBox { Content = "Only online characters", IsChecked = settings.FynnOnlineOnly,
            Foreground = System.Windows.Media.Brushes.White, Margin = new Thickness(8, 4, 4, 4),
            ToolTip = "Include only characters with an active Airgetlam client." };
        onlineOnly.Click += (_, _) =>
        {
            settings.FynnOnlineOnly = onlineOnly.IsChecked == true;
            SaveSettings();
            harvest.Reset();
            harvestStatus.Text = "";
            nextHarvestCheck = default;
            _ = CheckHarvestAsync();
        };
        repeat.Children.Add(onlineOnly);
        parent.Children.Add(repeat);
        parent.Children.Add(harvestStatus);
        fynnMode.SelectionChanged += (_, _) =>
        {
            if (!ready) return;
            settings.FynnAlert = fynnMode.SelectedItem as string ?? "Off";
            harvest.Reset();
            nextHarvestCheck = default;
            harvestStatus.Text = "";
            SaveSettings();
        };
    }

    private async Task CheckHarvestAsync()
    {
        if (!ready || closed || checkingHarvest || settings.FynnAlert == "Off" || DateTimeOffset.UtcNow < nextHarvestCheck) return;
        int version = connectionVersion;
        checkingHarvest = true;
        nextHarvestCheck = DateTimeOffset.UtcNow.AddSeconds(30);
        try
        {
            var data = await Get(ServiceUrl, "/api/v2/inventory/owned?owners_only=true");
            if (closed || version != connectionVersion || settings.FynnAlert == "Off") return;
            bool onlyOnline = settings.FynnOnlineOnly;
            JsonArray? clients = null;
            if (onlyOnline)
            {
                var response = await Get(ServiceUrl, "/api/v2/clients");
                if (closed || version != connectionVersion || settings.FynnAlert == "Off" || !settings.FynnOnlineOnly) return;
                clients = response["clients"]?.AsArray() ?? throw new System.Text.Json.JsonException("Online characters unavailable.");
            }
            var owners = data["owners"]?.AsArray() ?? throw new System.Text.Json.JsonException("Cage data unavailable.");
            var path = Path.Combine(directory, "fynn-history.json");
            var history = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) : null;
            var now = DateTimeOffset.UtcNow;
            int count = HarvestReminder.CountReady(owners, history, now, clients);
            bool missingSound = settings.FynnAlert == "Sound" && !File.Exists(settings.FynnSound);
            harvestStatus.Text = missingSound ? "Choose a sound to enable reminders." : $"Cages ready for harvest: {count}";
            if (harvest.Due(count, now, settings.FynnMinutes, missingSound || combat.IsActive(now)))
                PlayAlert(settings.FynnAlert, settings.FynnSound, count == 1 ? "A Fynn cage is ready to harvest." : $"{count} Fynn cages are ready to harvest.");
            nextHarvestCheck = harvest.NextCheck(now, settings.FynnMinutes);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or
            System.Text.Json.JsonException or InvalidOperationException or IOException or UnauthorizedAccessException or UriFormatException)
        {
            if (!closed && version == connectionVersion && settings.FynnAlert != "Off")
                harvestStatus.Text = "Cannot check cages. Retrying in 30 seconds. " + ex.Message;
        }
        finally { checkingHarvest = false; }
    }

    private void AddFynnTab(TabControl tabs)
    {
        void RefreshFynn()
        {
            nextAccountInventoryPoll = default;
            _ = Poll();
        }
        var panel = new DockPanel();
        var refresh = Button("Refresh", RefreshFynn);
        DockPanel.SetDock(refresh, Dock.Top);
        refresh.HorizontalAlignment = HorizontalAlignment.Left;
        panel.Children.Add(refresh);
        DockPanel.SetDock(fynnSummary, Dock.Top);
        panel.Children.Add(fynnSummary);
        foreach (var (label, field, width) in new[] {
            ("Character","Name",145), ("Cages","Count",70), ("Blossoming cages (local)","Status",345),
            ("Gem A","A",75), ("Gem B","B",75), ("Gem C","C",75),
            ("Sold","Sold",65), ("Gold","Gold",115), ("Pinecones","Cones",100), ("Cages checked","Checked",185) })
            AddColumn(fynnGrid, label, field, width);
        panel.Children.Add(fynnGrid);
        fynnTab.Content = panel;
        tabs.Items.Add(fynnTab);
        tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, tabs) && fynnTab.IsSelected) RefreshFynn(); };
    }

    // Fynni gem ranks from ItemDB descriptions. IDs overlap across ranks.
    private static int GemRank(string id) => int.TryParse(id, out int item) ? item switch
    {
        72182 or 72188 or 72189 or 72191 or 72195 or 72199 or 72200 or 72202 or 72205 or 72207 or 72213 or 72218 or 72219 or 72221 or 72226 => 0,
        72164 or 72168 or 72173 or 72175 or 72179 or 72184 or 72186 or 72192 or 72197 or 72203 or 72204 or 72206 or 72208 or 72211 or 72212 or 72214 or 72216 or 72217 or 72220 or 72225 => 1,
        72129 or 72131 or 72140 or 72141 or 72142 or 72148 or 72150 or 72158 or 72159 or 72160 or 72161 or 72177 or 72178 or 72180 or 72181 or 72193 or 72194 or 72196 or 72198 or 72201 or 72209 or 72210 or 72215 or 72224 => 2,
        _ => -1
    } : -1;

    private static DateTimeOffset FynnDate(JsonNode? n) =>
        DateTimeOffset.TryParse(n?.ToString(), out var time) ? time : default;

    private static string CageStatus(JsonNode? cage)
    {
        var prefix = cage?["Template"]?.ToString() == "621" ? "Special - " : "";
        var ready = FynnDate(cage?["Ready"]);
        if (ready == default) return prefix + (cage?["Link"]?.ToString() == "0" ? "Empty" : "Unknown");
        var pet = cage?["Race"]?.ToString() switch {
            "33071" => "Succubus", "33085" => "Lizard Witch", "33093" => "Spider Goblin", _ => "Gem"
        };
        var left = ready - DateTimeOffset.UtcNow;
        return prefix + pet + (left <= TimeSpan.Zero ? " - Ready" :
            $" - {(int)left.TotalHours}h {left.Minutes:00}m ({ready.LocalDateTime:MM/dd h:mm tt})");
    }

    private void RenderFynn(JsonNode data)
    {
        var gems = new Dictionary<string, long[]>();
        foreach (var item in (data["items"]?.AsArray() ?? []).OfType<JsonObject>())
        {
            int rank = GemRank(AuctionData.Text(item["item_id"]));
            if (rank < 0) continue;
            var id = AuctionData.Text(item["owner_id"]);
            if (!gems.TryGetValue(id, out var counts)) gems[id] = counts = new long[3];
            counts[rank] += long.TryParse(item["quantity"]?.ToString(), out var q) ? Math.Max(1,q) : 1;
        }
        JsonNode? archive = null;
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MabiStonks", "fynn-history.json");
        try { if (File.Exists(path)) archive = JsonNode.Parse(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { fynnSummary.Text = "Cannot read local Fynn history. " + ex.Message; return; }

        // Keep a character visible after the last cage is emptied.
        var activityPath = Path.ChangeExtension(path, "activity");
        var observed = new HashSet<string>();
        try
        {
            if (File.Exists(activityPath)) observed.UnionWith(File.ReadLines(activityPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { fynnSummary.Text = "Cannot read cage activity. " + ex.Message; return; }
        var previousCount = observed.Count;
        long gold = 0, cones = 0, sold = 0;
        var rows = new List<object>();
        foreach (var owner in (data["owners"]?.AsArray() ?? []).OfType<JsonObject>().Where(o => AuctionData.Text(o["kind"]) == "character").OrderBy(o => AuctionData.Text(o["name"])))
        {
            var id = AuctionData.Text(owner["id"]);
            var live = owner["fynn"];
            var old = archive?[id];
            var state = HarvestReminder.Latest(live, old);
            var at = FynnDate(state?["At"]);
            var complete = AuctionData.Text(owner["complete"]) == "true";
            var cages = state?["Cages"]?.AsArray() ?? [];
            // A facility template alone doesn't establish that a cage has been used.
            static bool HasActivity(JsonNode? snapshot) =>
                snapshot?["Cages"]?.AsArray().Any(c =>
                    FynnDate(c?["Ready"]) != default ||
                    ulong.TryParse(c?["Link"]?.ToString(), out var link) && link != 0) == true;
            if (HasActivity(live) || HasActivity(old)) observed.Add(id);
            if (!observed.Contains(id)) continue;
            long Total(string key) => (live?[key]?.GetValue<long>() ?? 0) + (old?[key]?.GetValue<long>() ?? 0);
            gold += Total("Gold"); cones += Total("Cones"); sold += Total("Sold");
            string Gem(int rank) => complete ? (gems.GetValueOrDefault(id)?[rank] ?? 0).ToString("N0") : "?";
            rows.Add(new {
                Name = AuctionData.Text(owner["name"]), Count = at == default ? "?" : cages.Count.ToString(),
                Status = at == default ? "Visit homestead to check" : cages.Count == 0 ? "None" : string.Join(Environment.NewLine, cages.Select(CageStatus)),
                A = Gem(0), B = Gem(1), C = Gem(2), Sold = Total("Sold"), Gold = GoldDisplay.Format(Total("Gold")), Cones = Total("Cones").ToString("N0"),
                Checked = at == default ? "" : at.LocalDateTime.ToString("MM/dd/yy h:mm tt")
            });
        }
        fynnGrid.ItemsSource = rows;
        if (observed.Count != previousCount)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(activityPath)!);
                File.WriteAllLines(activityPath + ".tmp", observed);
                File.Move(activityPath + ".tmp", activityPath, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { fynnSummary.Text = "Cannot save cage activity. " + ex.Message; return; }
        }
        fynnSummary.Text = $"Recorded whistle sales   {sold:N0} sold    {GoldDisplay.Format(gold)} gold    {cones:N0} pinecones    |    ? = not observed or incomplete";
    }
}
