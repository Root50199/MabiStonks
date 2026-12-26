using Companion;
using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace TuanTimer;

// Currency.xml maps inventory class IDs and wallet-only currency IDs to GUI sprites.
internal sealed class CurrencyIcons
{
    private readonly Dictionary<string, ItemIcon> byClass = [];
    private readonly Dictionary<string, ItemIcon> byCurrency = [];
    private DateTime loaded;

    internal ItemIcon? Find(string itemId, string name)
    {
        if (itemId.Length != 0) return byClass.GetValueOrDefault(itemId);
        return byCurrency.GetValueOrDefault(name switch
        {
            "Carried gold" or "Bank gold" or "Bank gold limit" => "1",
            "Ducats" => "50000",
            "Seasonal Ducats" => "50001",
            _ => ""
        });
    }

    internal static CurrencyIcons Read(CurrencyIcons previous)
    {
        try
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Nuadha", "game-data.json");
            var modified = File.GetLastWriteTimeUtc(file);
            if (previous.loaded == modified) return previous;
            using var json = JsonDocument.Parse(File.ReadAllBytes(file));
            string? PathSetting(string key) => json.RootElement.TryGetProperty(key, out var value) &&
                value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var root = PathSetting("DumpRoot");
            if (string.IsNullOrWhiteSpace(root)) root = PathSetting("DumpLocation");
            if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) ||
                !char.IsAsciiLetter(root[0]) || root[1] != ':') return previous;
            if (Directory.Exists(Path.Combine(root, "data"))) root = Path.Combine(root, "data");
            using var stream = File.OpenRead(Path.Combine(root, "db", "Currency.xml"));
            using var reader = XmlReader.Create(stream, new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4_000_000 });
            var catalog = new CurrencyIcons { loaded = modified };
            foreach (var icon in XDocument.Load(reader).Descendants("Icon"))
            {
                string? sprite = (string?)icon.Attribute("IconImage");
                if (string.IsNullOrEmpty(sprite) || sprite.Length > 128 ||
                    sprite.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))) continue;
                var asset = new FileInfo(Path.Combine(root, "gfx", "gui", "Icon_Currency", sprite + ".dds"));
                if (!asset.Exists || asset.Length is < 128 or > 262144) continue;
                var raster = ItemIconRenderer.Render(File.ReadAllBytes(asset.FullName), "", []);
                if (raster == null) continue;
                var bitmap = BitmapSource.Create(raster.Width, raster.Height, 96, 96, PixelFormats.Bgra32,
                    null, raster.Bgra, raster.Width * 4);
                bitmap.Freeze();
                var image = new ItemIcon(bitmap);
                if ((string?)icon.Attribute("ClassId") is string id) catalog.byClass[id] = image;
                if ((string?)icon.Attribute("Id") is string currency) catalog.byCurrency[currency] = image;
            }
            return catalog;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or
            JsonException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return previous;
        }
    }
}
