using MMTV.RSS.Models;
using MMTV.Trend;
using NLog;
using System.Globalization;
using System.Xml;

namespace MMTV.RmuImporterService;

internal sealed class ForecastXmlEnricher
{
    private sealed record AxleWheelsetGroup(long AxleComponentId, HashSet<long> ForecastObjectIds);

    private const int UNAVAILABLE_MILEAGE = 999999;
    private const int MAX_VALID_MILEAGE = UNAVAILABLE_MILEAGE - 1;
    private static readonly DateTime MAX_XML_FORECAST_DATE = new(2099, 12, 31);
    private static readonly string[] ORDERED_ALARM_MEASURE_NAMES =
    {
        "Flange-height", "Flange-width", "Flange-angle", "Flange-gradient",
        "Rim-width", "Rim-thickness", "Hollow-tread", "Diameter"
    };
    private readonly XmlDocument m_document;
    private readonly Dictionary<(long ObjectId, string Name), List<XmlElement>> m_nodes = new();
    private readonly List<AxleWheelsetGroup> m_axleWheelsetGroups = new();
    private readonly List<XmlElement> m_supportedComponents = new();
    private readonly string m_dateOffset;

    private ForecastXmlEnricher(XmlDocument document)
    {
        m_document = document;
        string? offset = document.SelectSingleNode("/System/Time-zone/Offset")?.InnerText.Trim();
        m_dateOffset = DateTimeOffset.TryParseExact($"2000-01-01T00:00:00{offset}",
            "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedOffset)
            ? parsedOffset.ToString("zzz", CultureInfo.InvariantCulture) : string.Empty;
    }

    internal static ForecastXmlEnricher? Prepare(XmlDocument document)
    {
        string? system = document.DocumentElement?.GetAttribute("Name");
        bool wpms = string.Equals(system, "WPMS", StringComparison.OrdinalIgnoreCase);
        bool pms = string.Equals(system, "PMS", StringComparison.OrdinalIgnoreCase);
        if (!wpms && !pms) return null;

        var prepared = new ForecastXmlEnricher(document);
        foreach (XmlElement axle in document.SelectNodes("//Axle")!)
        {
            if (!long.TryParse(axle.GetAttribute("Id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long axleId))
                continue;
            var axleComponent = axle.ChildNodes.OfType<XmlElement>().FirstOrDefault(child =>
                child.Name == "Component" && child.GetAttribute("Type").Equals("Axle_c", StringComparison.OrdinalIgnoreCase));
            if (axleComponent == null
                || !long.TryParse(axleComponent.GetAttribute("Id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long axleComponentId))
                continue;

            var forecastObjectIds = new HashSet<long> { axleId, axleComponentId };
            foreach (XmlElement component in axle.ChildNodes.OfType<XmlElement>()
                .Where(child => child.Name == "Component"
                    && (child.GetAttribute("Type").Equals("Axle_c", StringComparison.OrdinalIgnoreCase)
                        || child.GetAttribute("Type").Equals("Wheel", StringComparison.OrdinalIgnoreCase))))
            {
                if (long.TryParse(component.GetAttribute("Id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long componentId))
                    forecastObjectIds.Add(componentId);
            }
            prepared.m_axleWheelsetGroups.Add(new AxleWheelsetGroup(axleComponentId, forecastObjectIds));
        }

        foreach (XmlElement component in document.SelectNodes("//Component")!)
        {
            string type = component.GetAttribute("Type");
            bool supported = wpms
                ? type.Equals("Wheel", StringComparison.OrdinalIgnoreCase)
                    || type.Equals("Axle_c", StringComparison.OrdinalIgnoreCase)
                    || type.Equals("Axle", StringComparison.OrdinalIgnoreCase)
                : type.Equals("Pantograph", StringComparison.OrdinalIgnoreCase);
            if (!supported) continue;
            prepared.m_supportedComponents.Add(component);
            bool isAxleComponent = type.Equals("Axle_c", StringComparison.OrdinalIgnoreCase);
            foreach (var obsolete in component.ChildNodes.OfType<XmlElement>()
                .Where(child => IsLegacyForecastElement(child.Name)
                    || child.Name == "Measure" && IsLegacyForecastElement(child.GetAttribute("Name")))
                .ToArray())
                component.RemoveChild(obsolete);
            var measures = component.ChildNodes.OfType<XmlElement>()
                .Where(child => child.Name == "Measure" && !IsForecastElement(child.GetAttribute("Name"))
                    && !child.GetAttribute("Name").EndsWith("_No_Corrected", StringComparison.Ordinal)).ToArray();
            var forecastMeasures = measures
                .Select(measure => (Template: measure, Name: ToForecastMeasureName(measure.GetAttribute("Name"))))
                .OrderBy(item => GetAlarmMeasureOrder(item.Name))
                .ToArray();
            foreach (var measure in forecastMeasures)
            {
                prepared.AddNode(component, measure.Template, $"Next-Alarm-Date-{measure.Name}");
            }
            if (!isAxleComponent)
                prepared.AddNode(component, measures.FirstOrDefault(), "Next-Replacement-Date-Diameter");
            foreach (var measure in forecastMeasures)
                prepared.AddNode(component, measure.Template, $"Mileage-to-Next-Alarm-{measure.Name}");
            prepared.AddNode(component, measures.FirstOrDefault(), "Next-Reprofiling-Date");
            prepared.AddNode(component, measures.FirstOrDefault(), "Mileage-to-Next-Reprofiling");
            if (!isAxleComponent)
                prepared.AddNode(component, measures.FirstOrDefault(), "Mileage-to-Next-Replacement-Diameter");
            prepared.OrderForecastMeasures(component);
        }
        return prepared;
    }

    private static string ToForecastMeasureName(string measureName)
    {
        string[] parts = measureName.Split('_');
        return parts.Length == 1
            ? measureName
            : parts[0] + "-" + string.Join("-", parts.Skip(1).Select(part => part.ToLowerInvariant()));
    }

    private static int GetAlarmMeasureOrder(string measureName)
    {
        int index = Array.IndexOf(ORDERED_ALARM_MEASURE_NAMES, measureName);
        return index < 0 ? ORDERED_ALARM_MEASURE_NAMES.Length : index;
    }

    private void OrderForecastMeasures(XmlElement component)
    {
        var forecastNodes = component.ChildNodes.OfType<XmlElement>()
            .Where(child => child.Name == "Measure" && IsForecastElement(child.GetAttribute("Name")))
            .ToArray();
        var alarmDateNodes = forecastNodes
            .Where(node => node.GetAttribute("Name").StartsWith("Next-Alarm-Date-", StringComparison.Ordinal))
            .OrderBy(node => GetAlarmMeasureOrder(node.GetAttribute("Name")["Next-Alarm-Date-".Length..]));
        var replacementDateNodes = forecastNodes
            .Where(node => node.GetAttribute("Name") == "Next-Replacement-Date-Diameter");
        var alarmMileageNodes = forecastNodes
            .Where(node => node.GetAttribute("Name").StartsWith("Mileage-to-Next-Alarm-", StringComparison.Ordinal))
            .OrderBy(node => GetAlarmMeasureOrder(node.GetAttribute("Name")["Mileage-to-Next-Alarm-".Length..]));
        string[] maintenanceNames =
        {
            "Next-Reprofiling-Date", "Mileage-to-Next-Reprofiling", "Mileage-to-Next-Replacement-Diameter"
        };
        var maintenanceNodes = maintenanceNames
            .Select(name => forecastNodes.FirstOrDefault(node => node.GetAttribute("Name") == name))
            .Where(node => node != null)
            .Cast<XmlElement>();
        var orderedNodes = alarmDateNodes.Concat(replacementDateNodes).Concat(alarmMileageNodes).Concat(maintenanceNodes).ToArray();
        XmlNode? additionalData = component.SelectSingleNode("AdditionalData");
        foreach (XmlElement node in orderedNodes)
            component.RemoveChild(node);
        foreach (XmlElement node in orderedNodes)
            component.InsertBefore(node, additionalData);
    }

    private void AddNode(XmlElement component, XmlElement? template, string name)
    {
        var existing = component.ChildNodes.OfType<XmlElement>().FirstOrDefault(child => child.Name == "Measure"
            && child.GetAttribute("Name") == name);
        var legacyElement = component.ChildNodes.OfType<XmlElement>().FirstOrDefault(child => child.Name == name);
        var node = existing ?? (XmlElement?)template?.CloneNode(true) ?? m_document.CreateElement("Measure");
        node.SetAttribute("Name", name);
        node.SetAttribute("Value", name.StartsWith("Mileage-", StringComparison.Ordinal)
            ? UNAVAILABLE_MILEAGE.ToString(CultureInfo.InvariantCulture)
            : string.Empty);
        node.RemoveAttribute("QualityInfo");
        node.SetAttribute("Quality", "100");
        node.SetAttribute("Tolerance", "NO_RANGE");
        if (legacyElement != null) component.RemoveChild(legacyElement);
        if (existing == null) component.InsertBefore(node, component.SelectSingleNode("AdditionalData"));
        if (long.TryParse(component.GetAttribute("Id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long id))
            MapNode(id, name, node);
        if (component.GetAttribute("Type").Equals("Axle_c", StringComparison.OrdinalIgnoreCase)
            && component.ParentNode is XmlElement parent && parent.GetAttribute("Type").Equals("Axle", StringComparison.OrdinalIgnoreCase)
            && !name.StartsWith("Next-Alarm-", StringComparison.Ordinal) && !name.StartsWith("Mileage-to-Next-Alarm-", StringComparison.Ordinal)
            && long.TryParse(parent.GetAttribute("Id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long axleId))
            MapNode(axleId, name, node);
    }

    private void MapNode(long id, string name, XmlElement node)
    {
        if (!m_nodes.TryGetValue((id, name), out var nodes))
            m_nodes[(id, name)] = nodes = new List<XmlElement>();
        nodes.Add(node);
    }

    internal void FilterEnabledMeasures(IEnumerable<RssMeasureType> measureTypes, IEnumerable<RssType> objectTypes, long systemId)
    {
        var objectTypeIds = objectTypes
            .GroupBy(type => type.InternalObjectType, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.Ordinal);
        var enabledMeasures = measureTypes
            .Where(measure => measure.Enabled && measure.IdSystemType == systemId && measure.IdObjectType.HasValue)
            .Select(measure => (measure.IdObjectType!.Value, measure.InternalMeasureType))
            .ToHashSet();

        foreach (XmlElement component in m_supportedComponents)
        {
            bool hasObjectType = objectTypeIds.TryGetValue(component.GetAttribute("Type"), out long objectTypeId);

            var allowedNames = component.ChildNodes.OfType<XmlElement>()
                .Where(child => child.Name == "Measure" && !IsForecastElement(child.GetAttribute("Name"))
                    && !child.GetAttribute("Name").EndsWith("_No_Corrected", StringComparison.Ordinal)
                    && hasObjectType && enabledMeasures.Contains((objectTypeId, child.GetAttribute("Name"))))
                .Select(child => ToForecastMeasureName(child.GetAttribute("Name")))
                .ToHashSet(StringComparer.Ordinal);

            foreach (var node in component.ChildNodes.OfType<XmlElement>().Where(child => child.Name == "Measure").ToArray())
            {
                string name = node.GetAttribute("Name");
                const string datePrefix = "Next-Alarm-Date-";
                const string mileagePrefix = "Mileage-to-Next-Alarm-";
                string? measureName = name.StartsWith(datePrefix, StringComparison.Ordinal) ? name[datePrefix.Length..]
                    : name.StartsWith(mileagePrefix, StringComparison.Ordinal) ? name[mileagePrefix.Length..]
                    : null;
                if (measureName != null && !allowedNames.Contains(measureName))
                    component.RemoveChild(node);
            }
        }
    }

    internal void Apply(IReadOnlyList<TransitForecastSnapshotRow> snapshot, IEnumerable<RssMeasureType> measureTypes,
        string measurementsFile, Logger logger)
    {
        var measuresById = measureTypes.ToDictionary(measure => measure.Id, measure => measure.InternalMeasureType);
        var processed = new HashSet<(long Id, string Type, long? MeasureId)>();
        foreach (var row in snapshot.OrderByDescending(row => row.CalculationDate).ThenByDescending(row => row.Id))
        {
            if (!row.XmlObjectId.HasValue || !processed.Add((row.XmlObjectId.Value, row.ForecastType,
                row.ForecastType == "NEXT_ALARM" ? row.IdMeasureType : null))) continue;
            string? measure = row.IdMeasureType.HasValue ? measuresById.GetValueOrDefault(row.IdMeasureType.Value) : null;
            string? forecastMeasure = measure == null ? null : ToForecastMeasureName(measure);
            var tags = row.ForecastType switch
            {
                "NEXT_ALARM" when !string.IsNullOrWhiteSpace(forecastMeasure) => ($"Next-Alarm-Date-{forecastMeasure}", $"Mileage-to-Next-Alarm-{forecastMeasure}"),
                "REPROFILING" => ("Next-Reprofiling-Date", "Mileage-to-Next-Reprofiling"),
                "REPLACEMENT" => ("Next-Replacement-Date-Diameter", "Mileage-to-Next-Replacement-Diameter"),
                _ => (null, null)
            };
            if (tags.Item1 == null) continue;
            if (row.NextDate.HasValue)
            {
                var forecastDate = row.NextDate.Value.Year == DateTime.MaxValue.Year
                    ? MAX_XML_FORECAST_DATE
                    : row.NextDate.Value;
                SetValue(row.XmlObjectId.Value, tags.Item1,
                    forecastDate.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + m_dateOffset);
            }
            double mileage = row.MileageToNext ?? -1;
            double rounded;
            if (!double.IsFinite(mileage) || mileage < 0)
            {
                rounded = UNAVAILABLE_MILEAGE;
            }
            else
            {
                rounded = Math.Round(mileage, MidpointRounding.AwayFromZero);
                if (rounded > MAX_VALID_MILEAGE)
                {
                    logger.Warn("Forecast mileage {0} exceeds the maximum valid XML n6 value {1}; using reserved sentinel {2}.",
                        mileage, MAX_VALID_MILEAGE, UNAVAILABLE_MILEAGE);
                    rounded = UNAVAILABLE_MILEAGE;
                }
            }
            SetValue(row.XmlObjectId.Value, tags.Item2!, rounded.ToString("0", CultureInfo.InvariantCulture));
        }
        ApplyAxleWheelsetReprofiling(snapshot);

        string originalFile = Path.Combine(Path.GetDirectoryName(measurementsFile)!,
            Path.GetFileNameWithoutExtension(measurementsFile) + "_old" + Path.GetExtension(measurementsFile));
        if (!File.Exists(originalFile)) File.Copy(measurementsFile, originalFile);
        string temporaryFile = measurementsFile + ".tmp";
        try
        {
            m_document.Save(temporaryFile);
            File.Move(temporaryFile, measurementsFile, true);
        }
        finally
        {
            if (File.Exists(temporaryFile)) File.Delete(temporaryFile);
        }
    }

    private void ApplyAxleWheelsetReprofiling(IReadOnlyList<TransitForecastSnapshotRow> snapshot)
    {
        foreach (var group in m_axleWheelsetGroups)
        {
            var forecasts = snapshot.Where(row => row.XmlObjectId.HasValue
                && group.ForecastObjectIds.Contains(row.XmlObjectId.Value)
                && row.ForecastType is "NEXT_ALARM" or "REPROFILING").ToArray();

            DateTime? nextDate = forecasts
                .Where(row => row.NextDate.HasValue)
                .Select(row => row.NextDate)
                .Min();
            if (nextDate.HasValue)
                SetValue(group.AxleComponentId, "Next-Reprofiling-Date",
                    nextDate.Value.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + m_dateOffset);

            double? minimumMileage = forecasts
                .Where(row => row.MileageToNext.HasValue
                    && double.IsFinite(row.MileageToNext.Value)
                    && row.MileageToNext.Value >= 0
                    && Math.Round(row.MileageToNext.Value, MidpointRounding.AwayFromZero) <= MAX_VALID_MILEAGE)
                .Select(row => (double?)Math.Round(row.MileageToNext!.Value, MidpointRounding.AwayFromZero))
                .Min();
            SetValue(group.AxleComponentId, "Mileage-to-Next-Reprofiling",
                (minimumMileage ?? UNAVAILABLE_MILEAGE).ToString("0", CultureInfo.InvariantCulture));
        }
    }

    private void SetValue(long id, string name, string value)
    {
        if (m_nodes.TryGetValue((id, name), out var nodes))
            foreach (var node in nodes) node.SetAttribute("Value", value);
    }

    private static bool IsLegacyForecastElement(string name) =>
        name.StartsWith("Next_Alarm_Date_", StringComparison.Ordinal)
        || name.StartsWith("Mileage_to_Next_Alarm_", StringComparison.Ordinal)
        || name is "Next_Reprofiling_Date" or "Mileage_to_Next_Reprofiling"
            or "Next_Replacement_Date" or "Next_Replacement_Date_Diameter"
            or "Mileage_to_Next_Replacement" or "Mileage_to_Next_Replacement-Diameter";

    internal static bool IsForecastElement(string name) =>
        name.StartsWith("Next-Alarm-Date-", StringComparison.Ordinal)
        || name.StartsWith("Mileage-to-Next-Alarm-", StringComparison.Ordinal)
        || name is "Next-Reprofiling-Date" or "Mileage-to-Next-Reprofiling"
            or "Next-Replacement-Date-Diameter" or "Mileage-to-Next-Replacement-Diameter";
}