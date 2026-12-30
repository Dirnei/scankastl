using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using ScanStation.Settings;

namespace ScanStation.Scanning;

public enum FeederState
{
    Empty,
    Loaded,
    Jam,
    /// <summary>Any other state. Treated as "needs attention", because a firmware update may add states.</summary>
    Unknown
}

public sealed record ScannerStatus(FeederState Feeder, bool Idle);

public sealed record ScannerCapabilities(IReadOnlySet<int> Resolutions, IReadOnlySet<string> ColorModes, int MaxHeight);

public sealed record ScanSettings(int Resolution, ScanColorMode ColorMode)
{
    public string EsclColorMode => ColorMode == ScanColorMode.Color ? "RGB24" : "Grayscale8";
}

public class EsclException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Reading and writing of the eSCL documents that the station needs.</summary>
public static class EsclXml
{
    private static readonly XNamespace Scan = "http://schemas.hp.com/imaging/escl/2011/05/03";
    private static readonly XNamespace Pwg = "http://www.pwg.org/schemas/2010/12/sm";

    // A4 in 1/300 inch, the unit eSCL uses regardless of the scan resolution.
    private const int Width = 2480;
    private const int Height = 3508;

    public static ScannerStatus ParseStatus(string xml)
    {
        var root = Parse(xml, Scan + "ScannerStatus");
        var feeder = root.Element(Scan + "AdfState")?.Value.Trim() switch
        {
            "ScannerAdfEmpty" => FeederState.Empty,
            "ScannerAdfLoaded" => FeederState.Loaded,
            "ScannerAdfJam" => FeederState.Jam,
            _ => FeederState.Unknown
        };
        return new ScannerStatus(feeder, root.Element(Pwg + "State")?.Value.Trim() == "Idle");
    }

    public static ScannerCapabilities ParseCapabilities(string xml)
    {
        var duplex = Parse(xml, Scan + "ScannerCapabilities").Descendants(Scan + "AdfDuplexInputCaps").FirstOrDefault()
            ?? throw new EsclException("The scanner does not offer double-sided scanning.");
        var resolutions = duplex.Descendants(Scan + "DiscreteResolution")
            .Where(r => r.Element(Scan + "XResolution")?.Value == r.Element(Scan + "YResolution")?.Value)
            .Select(r => Number(r.Element(Scan + "XResolution")));
        return new ScannerCapabilities(
            resolutions.ToHashSet(),
            duplex.Descendants(Scan + "ColorMode").Select(c => c.Value.Trim()).ToHashSet(),
            Number(duplex.Element(Scan + "MaxHeight")));
    }

    public static string WriteScanSettings(ScanSettings settings)
    {
        var document = new XElement(Scan + "ScanSettings",
            new XAttribute(XNamespace.Xmlns + "scan", Scan),
            new XAttribute(XNamespace.Xmlns + "pwg", Pwg),
            new XElement(Pwg + "Version", "2.63"),
            new XElement(Scan + "Intent", "Document"),
            new XElement(Pwg + "ScanRegions",
                new XElement(Pwg + "ScanRegion",
                    new XElement(Pwg + "ContentRegionUnits", "escl:ThreeHundredthsOfInches"),
                    new XElement(Pwg + "XOffset", 0),
                    new XElement(Pwg + "YOffset", 0),
                    new XElement(Pwg + "Width", Width),
                    new XElement(Pwg + "Height", Height))),
            new XElement(Pwg + "InputSource", "Feeder"),
            new XElement(Scan + "ColorMode", settings.EsclColorMode),
            new XElement(Scan + "XResolution", settings.Resolution),
            new XElement(Scan + "YResolution", settings.Resolution),
            new XElement(Pwg + "DocumentFormat", "image/jpeg"),
            new XElement(Scan + "DocumentFormatExt", "image/jpeg"),
            new XElement(Scan + "Duplex", "true"));
        return """<?xml version="1.0" encoding="UTF-8"?>""" + document.ToString(SaveOptions.DisableFormatting);
    }

    private static XElement Parse(string xml, XName expectedRoot)
    {
        try
        {
            // XDocument.Parse refuses DTDs with external entities by default, so no resolver settings are needed.
            var root = XDocument.Parse(xml).Root!;
            return root.Name == expectedRoot
                ? root
                : throw new EsclException($"The scanner sent {root.Name.LocalName} instead of {expectedRoot.LocalName}.");
        }
        catch (XmlException e)
        {
            throw new EsclException("The scanner sent an unreadable answer.", e);
        }
    }

    private static int Number(XElement? element) =>
        int.TryParse(element?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new EsclException("The scanner sent incomplete capabilities.");
}
