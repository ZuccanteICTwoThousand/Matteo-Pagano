/*******************************************************************************************************
 * Author: Massimo Dalla Cia
 * Date: 29 - 07 - 2021
 * Copyright: Mermec Spa
 * Description: Main class to interact with DB and measurements files
 *******************************************************************************************************/

using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using MMTV.Mail;
using MMTV.MID.Library;
using MMTV.RSS.Models;
using MMTV.RSS.Pages;
using MMTV.Utilities;
using NLog;
using RmuImporter.Converters.Xml;
using RmuImporter.Elements.Xml;
using RmuReports;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using static Community.CsharpSqlite.Sqlite3;
using static MMTV.MID.Shared.SharedEnums;
using static MMTV.RSS.Pages.WSISTransitDetail;
using StatusManager = RmuImporter.Utility.Status.Manager;



namespace MMTV.RmuImporterService
{
    public enum StatusModule
    {
        Ready = 0,
        Running = 5,
        Ended = 10,
        Halted = 15,
        ErrorConfiguration = 20
    }

    public enum HandledError
    {
        OK = 0,
        GenericError = 5,

        ConfigGenericError = 20,
        ConfigFileNotFound = 22,
        ConfigSectionNotFound = 24,
        ConfigKeyNotFound = 26,
        ConfigValueNotSet = 28,
        ConfigNoDefaultValue = 30,

        InputPathNotFound = 40,
        ArchivePathNotFound = 42,
        RejectedPathNotFound = 44,

        ProcessGenericError = 240,
        ProcessStopTimeOut = 245
    }

    public class ProcessDb : IDisposable
    {
        private IConfiguration m_configuration = null!;

        private string m_DbConnectionString = "";
        private string m_DbName = "";
        private int m_goodQualityLevel = 80; // default value
        private int m_invalidMeasureValue = -1000; // default value
        private static Logger m_LogImporter = LogManager.GetCurrentClassLogger(); // MDC use another logger

        private string m_diagnosticRoot;
        private MIDLibrary m_diagnostic;

        private List<MMTV.RSS.Models.RssErrorType> m_rssErrorType = null!;
        public List<MMTV.RSS.Models.RssErrorType> RssErrorType { get { return m_rssErrorType; } }

        private List<MMTV.RSS.Models.RssType> m_rssTypes = null!;
        public List<MMTV.RSS.Models.RssType> RSSObjectType { get { return m_rssTypes; } }

        private List<MMTV.RSS.Models.RssModel> m_rssModels = null!;
        public List<MMTV.RSS.Models.RssModel> RSSModel { get { return m_rssModels; } }

        private List<MMTV.RSS.Models.RssSiteType> m_rssSiteTypes = null!;
        public List<MMTV.RSS.Models.RssSiteType> RssSiteType { get { return m_rssSiteTypes; } }

        private List<MMTV.RSS.Models.RssUnitType> m_rssUnitTypes = null!;
        public List<MMTV.RSS.Models.RssUnitType> RssUnitType { get { return m_rssUnitTypes; } }

        private List<MMTV.RSS.Models.RssMeasureType> m_rssMeasureType = null!;
        public List<MMTV.RSS.Models.RssMeasureType> RssMeasureType { get { return m_rssMeasureType; } }


        private List<MMTV.RSS.Models.RssStatusOnTransit> m_rssStatusOnTransitType = null!;

        public List<MMTV.RSS.Models.RssStatusOnTransit> RssStatusOnTransitType { get { return m_rssStatusOnTransitType; } }

        private List<MMTV.RSS.Models.RssLayoutPositionType> m_rssLayoutPositionType = null!;

        public List<MMTV.RSS.Models.RssLayoutPositionType> RssLayoutPositionType { get { return m_rssLayoutPositionType; } }

        private List<MMTV.RSS.Models.RssGroupTolerance> m_rssGroupTolerance = null!;

        public List<MMTV.RSS.Models.RssGroupTolerance> RssGroupTolerance { get { return m_rssGroupTolerance; } }

        private List<MMTV.RSS.Models.RssTolerance> m_rssTolerance = null!;

        public List<MMTV.RSS.Models.RssTolerance> RssTolerance { get { return m_rssTolerance; } }

        private List<MMTV.RSS.Models.RssSystemType> m_rssSystem = null!;

        public List<MMTV.RSS.Models.RssSystemType> RssSystem { get { return m_rssSystem; } }

        private List<MMTV.RSS.Models.RssSite> m_rssSite = null!;

        public List<MMTV.RSS.Models.RssSite> RssSite { get { return m_rssSite; } }

        private List<MMTV.RSS.Models.RssObjectsRegistry> m_rssObjectsRegistry = null!;

        public List<MMTV.RSS.Models.RssObjectsRegistry> RssObjectsRegistry { get { return m_rssObjectsRegistry; } }

        private List<MMTV.RSS.Models.RssMeasuresCategory> m_rssMeasureCategory = null!;

        public List<MMTV.RSS.Models.RssMeasuresCategory> RssMeasureCategory { get { return m_rssMeasureCategory; } }

        private List<MMTV.RSS.Models.RssObjectOrientation> m_rssObjectsOrientation = null!;

        public List<MMTV.RSS.Models.RssObjectOrientation> RssObjectOrientation { get { return m_rssObjectsOrientation; } }

        private List<MMTV.RSS.Models.RssTag> m_rssTags = null!;

        public List<MMTV.RSS.Models.RssTag> RssTags { get { return m_rssTags; } }

        private List<MMTV.RSS.Models.RssTagObjectRelation> m_rssTagObjectRelations = null!;

        public List<MMTV.RSS.Models.RssTagObjectRelation> RssTagObjectRelations { get { return m_rssTagObjectRelations; } }

        private Int32 m_codeGroup = 0;
        private Int32 CodeGroupNext { get { return ++m_codeGroup; } }

        private String m_TransitDir = "";

        public ProcessDb(string ConnectionString, IConfiguration conf)
        {
            m_LogImporter.Info("ProcessDb => Init");
            m_configuration = conf;
            m_DbConnectionString = ConnectionString;

            #region get DB name
            m_DbName = "RSS"; // default name
            string[] tokens = ConnectionString.Split(';');
            string? databaseToken = tokens.FirstOrDefault(t => t.StartsWith("Database="));

            if (databaseToken != null)
            {
                m_DbName = databaseToken.Split('=')[1];
            }
            #endregion

            m_goodQualityLevel = Int32.Parse(conf["RSS-API:Importer:goodQualityLevel"]);
            m_invalidMeasureValue = Int32.Parse(conf["RSS-API:Importer:invalidMeasureValue"]);
        }

        public void LoadDiagnostic(MIDLibrary diagnostic, string root)
        {
            m_diagnostic = diagnostic;
            m_diagnosticRoot = root;
        }

        /// <summary>
        /// Add thresholds in measurements file
        /// </summary>
        /// <param name="measurementsFile"></param>
        /// <returns></returns>
        private Tuple<string, int, int> EnrichXMLWithThresholds(string measurementsFile)
        {
            int nWarnings = 0;
            int nAlarms = 0;
            ILookup<(string MeasureName, string Model), RssTolerance>? tolerancesByMeasureAndModel = null;
            var toleranceCodes = new Dictionary<int, string>();

            string GetCachedToleranceCode(int groupId)
            {
                if (!toleranceCodes.TryGetValue(groupId, out var code))
                {
                    code = GetToleranceCodeFromId(groupId);
                    toleranceCodes.Add(groupId, code);
                }
                return code;
            }

            XmlDocument xmlDoc = new XmlDocument();

            xmlDoc.Load(measurementsFile);
            foreach (XmlNode component in xmlDoc.SelectNodes("//Component")!)
            {
                string type = component.Attributes!["Type"]!.Value;
                string model = component.Attributes!["Model"]!.Value;

                foreach (XmlNode measure in component.SelectNodes("Measure")!)
                {
                    string associateTolerance = "";
                    bool toleranceAlreadyPresent = false;

                    string measureName = measure.Attributes!["Name"]!.Value;

                    if (ForecastXmlEnricher.IsForecastElement(measureName))
                    {
                        XmlAttribute? qualityAttribute = measure.Attributes["Quality"];
                        if (qualityAttribute == null)
                        {
                            qualityAttribute = xmlDoc.CreateAttribute("Quality");
                            measure.Attributes.Append(qualityAttribute);
                        }
                        qualityAttribute.Value = "100";

                        XmlAttribute? toleranceAttribute = measure.Attributes["Tolerance"];
                        if (toleranceAttribute == null)
                        {
                            toleranceAttribute = xmlDoc.CreateAttribute("Tolerance");
                            measure.Attributes.Append(toleranceAttribute);
                        }
                        toleranceAttribute.Value = "NO_RANGE";
                        continue;
                    }

                    float measureValue = float.Parse(measure.Attributes!["Value"]!.Value, CultureInfo.InvariantCulture);
                    XmlAttribute? measureQualityAttribute = measure.Attributes["Quality"];
                    int? qualityValue = measureQualityAttribute == null
                        ? null
                        : int.Parse(measureQualityAttribute.Value, CultureInfo.InvariantCulture);

                    // For HBD system the tolerance may already be present in the XML file
                    if (ProcessManager.m_RSystem.Name.Equals("HBD") && measure.Attributes["Tolerance"] != null)
                    {
                        // Tolerance attribute is already in the XML, read it directly
                        associateTolerance = measure.Attributes["Tolerance"]!.Value;
                        toleranceAlreadyPresent = true;
                    }
                    else
                    {
                        tolerancesByMeasureAndModel ??= (
                            from tolerance in RssTolerance
                            join measureType in RssMeasureType on tolerance.IdMeasureType equals measureType.Id
                            join modelType in RSSModel on tolerance.IdModelType equals modelType.Id
                            where tolerance.IsValid == true
                            orderby tolerance.MinValue
                            select new { measureType.InternalMeasureType, modelType.InternalModel, Tolerance = tolerance }
                        ).ToLookup(item => (item.InternalMeasureType, item.InternalModel), item => item.Tolerance);

                        int toleranceCount = 0;
                        RssTolerance? firstTolerance = null;
                        RssTolerance? secondTolerance = null;
                        foreach (var tolerance in tolerancesByMeasureAndModel[(measureName, model)])
                        {
                            if (!(tolerance.MinValue <= measureValue && measureValue < tolerance.MaxValue))
                                continue;

                            toleranceCount++;
                            if (toleranceCount == 1)
                                firstTolerance = tolerance;
                            else if (toleranceCount == 2)
                                secondTolerance = tolerance;
                        }

                        if (toleranceCount == 0)
                        {
                            // no tolerance are available, then
                            associateTolerance = "NO_RANGE";
                        }
                        else if (toleranceCount == 1)
                        {
                            associateTolerance = GetCachedToleranceCode(firstTolerance!.IdGroupTolerance);
                        }
                        else if (toleranceCount == 2)
                        {
                            // in this situation we have that measure is equals to right end side of the first threshold
                            // and the left end side of the second threshold (we ordered thresholds in ASC mod considering their
                            // left end side). In this situation we have to check the left/right end side type (< or <=).

                            // case 1: th1 <= MeasureValue and MeasureValue <  th2  =>  select first threshold
                            // case 2: th1 <  MeasureValue and MeasureValue <= th2  =>  select second threshold
                            // case 3: th1 <  MeasureValue and MeasureValue <  th2  =>  none of these threshold

                            if (firstTolerance!.RightEndSideType.Equals("<="))
                            {
                                associateTolerance = GetCachedToleranceCode(firstTolerance.IdGroupTolerance);
                            }
                            else if (secondTolerance!.LeftEndSideType.Equals("<="))
                            {
                                associateTolerance = GetCachedToleranceCode(secondTolerance.IdGroupTolerance);
                            }
                            else
                            {
                                associateTolerance = "NO_RANGE";
                            }
                        }
                        else
                        {
                            // More than 2 tolerances is an unphysical situation - do not assign any tolerance
                            m_LogImporter.Error($"EnrichXMLWithThresholds: Unphysical situation, {toleranceCount} thresholds found for measure '{measureName}' (model={model}, value={measureValue}). No tolerance assigned.");
                            associateTolerance = "NO_RANGE";
                        }
                    }

                    // Count warnings and alarms for all systems (including HBD)
                    if (qualityValue.HasValue && associateTolerance.Equals("ALARM") && qualityValue.Value > m_goodQualityLevel)
                    {
                        nAlarms++;
                    }
                    else if (qualityValue.HasValue && associateTolerance.Equals("WARNING") && qualityValue.Value > m_goodQualityLevel)
                    {
                        nWarnings++;
                    }

                    // Add the Tolerance attribute in the XML only if not already present
                    if (!toleranceAlreadyPresent)
                    {
                        XmlAttribute attr = xmlDoc.CreateAttribute("Tolerance");
                        attr.Value = associateTolerance;
                        measure.Attributes.Append(attr);
                    }
                }
            }

            string newFile = measurementsFile.Replace(".xml", "_with_GT.xml");

            xmlDoc.Save(newFile);

            return Tuple.Create(newFile, nWarnings, nAlarms);
        }

        /// <summary>
        /// Writes on each Axle node the mileage the axle had at the transit date (read only from rss_objects_mileage):
        /// mileage = total_mileage, mileage1 = forward_mileage, mileage2 = backward_mileage
        /// </summary>
        public static void EnrichXMLWithAxleMileage(
            RSS_Context db,
            string measurementsFile,
            System.DateTime transitDate,
            IReadOnlyDictionary<long, AxleMileage>? loadedMileages = null)
        {
            XmlDocument xmlDoc = new XmlDocument();
            xmlDoc.Load(measurementsFile);

            var axles = new Dictionary<long, List<XmlElement>>();
            foreach (XmlElement axle in xmlDoc.SelectNodes("//Axle[@Id]")!)
            {
                if (long.TryParse(axle.GetAttribute("Id"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long axleId) && axleId > 0)
                {
                    if (!axles.TryGetValue(axleId, out var list))
                        axles[axleId] = list = new List<XmlElement>();
                    list.Add(axle);
                }
            }

            if (axles.Count == 0)
                return;

            // Reuse the values already read at the beginning of the import, so file and database carry the same mileage.
            var mileages = loadedMileages ?? LoadAxleMileages(db, axles.Keys.ToList(), transitDate);

            foreach (var (axleId, elements) in axles)
            {
                if (!mileages.TryGetValue(axleId, out var mileage))
                {
                    m_LogImporter.Warn($"EnrichXMLWithAxleMileage: no mileage found in rss_objects_mileage for axle {axleId} at {transitDate:yyyy-MM-dd HH:mm:ss}");
                    continue;
                }

                foreach (XmlElement element in elements)
                {
                    element.SetAttribute("mileage", mileage.Total.ToString(CultureInfo.InvariantCulture));
                    element.SetAttribute("mileage1", mileage.Forward.ToString(CultureInfo.InvariantCulture));
                    element.SetAttribute("mileage2", mileage.Backward.ToString(CultureInfo.InvariantCulture));
                }
            }

            xmlDoc.Save(measurementsFile);
        }

        /// <summary>Mileage of an axle at a given date, as stored in rss_objects_mileage.</summary>
        public sealed record AxleMileage(long Total, long Forward, long Backward);

        /// <summary>
        /// Reads from rss_objects_mileage the mileage each axle had at the transit date.
        /// The input file never carries the mileage: this table is its only source.
        /// </summary>
        public static Dictionary<long, AxleMileage> LoadAxleMileages(RSS_Context db, IReadOnlyCollection<long> axleIds, System.DateTime transitDate)
        {
            if (axleIds.Count == 0)
                return new Dictionary<long, AxleMileage>();

            return db.RssObjectsMileages
                .AsNoTracking()
                .Where(m => axleIds.Contains(m.IdObjects)
                    && m.StartDate <= transitDate
                    && (!m.EndDate.HasValue || m.EndDate.Value > transitDate))
                .OrderByDescending(m => m.StartDate)
                .Select(m => new { m.IdObjects, m.TotalMileage, m.ForwardMileage, m.BackwardMileage })
                .ToList()
                .GroupBy(m => m.IdObjects)
                .ToDictionary(g => g.Key, g => new AxleMileage(g.First().TotalMileage, g.First().ForwardMileage, g.First().BackwardMileage));
        }

        /// <summary>Axle objects of the transit, at any depth of the train tree (train, car, bogie, axle).</summary>
        public static List<XTObject> GetAxleObjects(IEnumerable<XTrain> trains)
        {
            var axles = new List<XTObject>();
            void Collect(IEnumerable<XTObject>? objects)
            {
                if (objects == null)
                    return;

                foreach (XTObject xtObject in objects)
                {
                    if (string.Equals(xtObject.Type, "Axle", StringComparison.Ordinal) && xtObject.Id > 0)
                        axles.Add(xtObject);
                    Collect(xtObject.Objects);
                }
            }

            foreach (XTrain train in trains)
                Collect(train.Objects);
            return axles;
        }

        /// <summary>
        /// Sets the total mileage read from rss_objects_mileage on every axle of the transit. The axle components
        /// (Axle_c and wheels) inherit it in CompleteComponent, so it is saved in rss_objects.mileage for all of them
        /// and used by trend and forecast.
        /// </summary>
        public static void ApplyAxleMileages(IEnumerable<XTObject> axles, IReadOnlyDictionary<long, AxleMileage> mileages)
        {
            foreach (XTObject axle in axles)
            {
                if (mileages.TryGetValue(axle.Id, out var mileage))
                    axle.milleage = mileage.Total;
            }
        }

        private string GetToleranceCodeFromId(int idTolerance)
        {
            var tolerances = RssGroupTolerance.Where(t => t.Id == idTolerance).ToList();

            if (tolerances.Count == 0)
            {
                return "NO_RANGE";
            }
            else
            {
                return tolerances.ElementAt(0).InternalCode;
            }
        }

        public bool LoadingRssTables()
        {
            bool result = true;
            m_LogImporter.Info("LoadingRssTables => Begin ");

            m_LogImporter.Info("LoadingRssTables => Try to connect to RSS ");

            using (MMTV.RSS.Models.RSS_Context db = new MMTV.RSS.Models.RSS_Context(m_DbConnectionString))
            {
                m_LogImporter.Info("LoadingRssTables => Connection OK ");

                try
                {
                    m_LogImporter.Info("LoadingRssTables => Load : RSS_ErrorType ");
                    m_rssErrorType = db.RssErrorTypes.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_Types ");
                    m_rssTypes = db.RssTypes.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_Models ");
                    m_rssModels = db.RssModels.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_SiteType ");
                    m_rssSiteTypes = db.RssSiteTypes.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_UnitType ");
                    m_rssUnitTypes = db.RssUnitTypes.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_MeasureType ");
                    m_rssMeasureType = db.RssMeasureTypes.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_StatusOnTransitType ");
                    m_rssStatusOnTransitType = db.RssStatusOnTransits.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_LayoutPositionType ");
                    m_rssLayoutPositionType = db.RssLayoutPositionTypes.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_MeasuresCategory ");
                    m_rssMeasureCategory = db.RssMeasuresCategories.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_GroupTolerance ");
                    m_rssGroupTolerance = db.RssGroupTolerances.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_Tolerance ");
                    m_rssTolerance = db.RssTolerances.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_System ");
                    m_rssSystem = db.RssSystemTypes.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_Site ");
                    m_rssSite = db.RssSites.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_ObjectsRegistry");
                    m_rssObjectsRegistry = db.RssObjectsRegistries.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_ObjectOrientation ");
                    m_rssObjectsOrientation = db.RssObjectOrientations.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_Tags ");
                    m_rssTags = db.RssTags.ToList();

                    m_LogImporter.Info("LoadingRssTables => Load : RSS_ObjectsTags ");
                    m_rssTagObjectRelations = db.RssTagObjectRelations.ToList();
                }
                catch (Exception ex)
                {
                    result = false;
                    m_LogImporter.Error("LoadingRssTables => Error : " + ex.ToString() + (ex.InnerException != null ? " - Other : " + ex.InnerException.Message : ""));
                }
            }

            m_LogImporter.Info("LoadingRssTables => End > Result : " + result);
            return result;
        }

        /// <summary>
        /// Main method used to import data into the DB
        /// </summary>
        /// <param name="basePath"></param>
        /// <returns></returns>
        public bool Elaborate(String basePath)
        {
            Stopwatch sw = new Stopwatch();
            sw.Start();

            m_TransitDir = basePath; // save the transit directory in the local var of this class so it is accessible from all methods of this class

            bool result = true;
            string? savedVideo = null;
            m_LogImporter.Info("Elaborate => Begin");
            m_codeGroup = 0;
            try
            {
                var rSystem = ProcessManager.m_RSystem;
                var header = rSystem.Header;
                var firstTrain = rSystem.Trains?.FirstOrDefault() ?? rSystem.Train;

                // Measurements system
                rSystem.IdSystem = GetIdSystem(rSystem.Name);
                m_LogImporter.Info("Elaborate => System (Name/IdSystem) : " + rSystem.Name + "/" + rSystem.IdSystem);

                // Transit site
                header.IdSite = GetIdSite(header.Site);
                m_LogImporter.Info("Elaborate => Site (Name/IdSite) : " + rSystem.Name + "/" + header.IdSite);
                if (header.IdSite <= 0)
                {
                    result = false;
                    m_LogImporter.Error(
                        "Elaborate => Transit rejected: site '{0}' is not configured in rss_site (TransitId={1}, System={2}). Configured sites (Id:InternalSite (UserSite)): {3}",
                        header.Site,
                        header.TransitID,
                        rSystem.Name,
                        RssSite == null
                            ? "not loaded"
                            : string.Join(
                                "; ",
                                RssSite.Select(site =>
                                    $"{site.Id}:{site.InternalSite} ({site.UserSite})")));
                    return result;
                }

                // System status during the transit
                header.IdStatusOnTransit = GetStatusOnTransit(header.StatusOnTransitCode);
                m_LogImporter.Info("Elaborate => Status On Transit (Name/IdStatusOnTransit) : " + rSystem.Name + "/" + header.IdStatusOnTransit);

                // Axle mileage: read it from rss_objects_mileage before anything else, then use it for the objects saved
                // in the database (and so for trend and forecast) and for the Axle nodes of the measurements file.
                IReadOnlyDictionary<long, AxleMileage>? axleMileages = null;
                try
                {
                    var transitAxles = GetAxleObjects(ProcessManager.m_RSystem.Trains);
                    using (var mileageDb = new MMTV.RSS.Models.RSS_Context(m_DbConnectionString))
                    {
                        axleMileages = LoadAxleMileages(
                            mileageDb,
                            transitAxles.Select(axle => axle.Id).Distinct().ToList(),
                            header.DateTimeEntry);
                    }
                    ApplyAxleMileages(transitAxles, axleMileages);
                    m_LogImporter.Info($"Elaborate => Axle mileage read from rss_objects_mileage for {axleMileages.Count} of {transitAxles.Count} axles");
                }
                catch (Exception ex)
                {
                    m_LogImporter.Error("Elaborate => Cannot read axle mileage from rss_objects_mileage: " + ex);
                }

                // Object tag
                var completionLookupCache = new CompletionLookupCache(this);

                foreach (XTrain transitTrain in ProcessManager.m_RSystem.Trains)
                {
                    transitTrain.IdTag = GetIdTag(transitTrain.Tag);
                    m_LogImporter.Info("Elaborate => Tag (Code/IdTag) : " + transitTrain.Tag + "/" + transitTrain.IdTag);

                    // Train type
                    transitTrain.IdType = GetIdObjectType("Train");
                    transitTrain.IdModel = GetIdModelType(transitTrain.IdType, transitTrain.Model);

                    // Train ID
                    m_LogImporter.Info("Elaborate => Train (Code/IdCode) : " + transitTrain.CustomerCode + "/" + transitTrain.Id);

                    // Components loading
                    if (transitTrain.Components != null && transitTrain.Components.Count > 0)
                    {
                        m_LogImporter.Info("Elaborate => Has components, count : " + transitTrain.Components.Count);
                        foreach (XComponent xComp in transitTrain.Components)
                            CompleteComponent(xComp, null, completionLookupCache);
                    }

                    // Objects loading
                    if (transitTrain.Objects != null && transitTrain.Objects.Count > 0)
                    {
                        m_LogImporter.Info("Elaborate => Has objects, count : " + transitTrain.Objects.Count);
                        foreach (XTObject xtObject in transitTrain.Objects)
                            CompleteObject(xtObject, completionLookupCache);
                    }
                }

                m_LogImporter.Info("Elaborate => Begin import");

                using (MMTV.RSS.Models.RSS_Context db = new MMTV.RSS.Models.RSS_Context(m_DbConnectionString))
                {
                    // Count number of axles with any alarms, warnings or under quality
                    CountAnomaliesOnWheelsets(db);

                    m_LogImporter.Info($"Wheelsets with at least one warning: {ProcessManager.m_RSystem.Header.AxleCounterWarning}");
                    m_LogImporter.Info($"Wheelsets with at least one alarm: {ProcessManager.m_RSystem.Header.AxleCounterError}");
                    m_LogImporter.Info($"Wheelsets with at least one under quality: {ProcessManager.m_RSystem.Header.AxleCounterUnderQuality}");
                    m_LogImporter.Info($"Wheelsets with too fast speed: {ProcessManager.m_RSystem.Header.AxleTooFast}");


                    // Method to enrich data indicating how many errors, warnings and under qualities there are in the object and in
                    // the objects below (i.s. a bogie will have the sum of errors of all its wheels and axles)
                    EnrichObjectsWithErrorsWarningsUnderQualities();


                    if (Worker.m_diagnosticEnabled)
                    {
                        try
                        {
                            string size = db.Database.SqlQuery<string?>(
                                $"SELECT pg_size_pretty(pg_database_size({m_DbName})) AS \"Value\"")
                                .AsEnumerable().Single() ?? string.Empty;
                            m_diagnostic.FillPublicStatus(m_diagnosticRoot, "DB_RSS_size", size, GravityLevels.Info, 60); // MT change 60 to expired
                            m_LogImporter.Info($"DB RSS size: {size}");
                        }
                        catch (Exception e)
                        {
                            m_LogImporter.Error("The DB RSS does not exist or some other problems shows up retrieving the DB size: " + Environment.NewLine +
                                e.Message + Environment.NewLine +
                                (e.InnerException is not null ? e.InnerException.Message : " - no inner - ") +
                                e.StackTrace);
                        }

                    }

                    m_LogImporter.Info("Elaborate => Start transaction to import new transit");
                    long? importedTransitEventId = null;
                    IReadOnlyList<Trend.TransitForecastSnapshotRow>? forecastSnapshot = null;
                    using var transaction = db.Database.BeginTransaction();
                    try
                    {
                        m_LogImporter.Info("Importing transit {0} (system={1}, site={2})", header.TransitID, rSystem.IdSystem, header.IdSite);

                        bool transitExists = (from it in db.RssIndexingTables
                                              where
                                              it.IdSystemType == rSystem.IdSystem &&
                                              it.IdSite == header.IdSite &&
                                              it.TransitId.Equals(header.TransitID)
                                              select it).Any();

                        sw.Restart();
                        if (transitExists)
                        {
                            // if this query is slow try this SQL script: 
                            // CREATE INDEX ON rss_measures(id_object);
                            // CREATE INDEX ON rss_objects(id_parent);

                            savedVideo = (from te in db.RssTransitEvents
                                          join idx in db.RssIndexingTables on te.Id equals idx.IdTransitEvent
                                          where
                                                                                        te.TransitId == header.TransitID &&
                                                                                        idx.IdSite == header.IdSite
                                          select te.Video).FirstOrDefault();

                            CommonQueries.SystemTransit_Delete(m_DbConnectionString, rSystem.IdSystem,
                                header.IdSite, header.TransitID);
                        }
                        if (transitExists)
                        {
                            m_LogImporter.Info("Deleted existing transit {0} in {1} ms", header.TransitID, sw.ElapsedMilliseconds);
                        }

                        Int64 idTransitEvent = (from rit in db.RssIndexingTables
                                                where
                                                rit.IdSystemType == rSystem.IdSystem &&
                                                rit.IdSite == header.IdSite &&
                                                rit.TransitId == header.TransitID
                                                select rit.Id).FirstOrDefault();

                        if (idTransitEvent <= 0)
                        {
                            idTransitEvent = CommonQueries.Get_Sq_By_SiteAndTable(db, "rss_transit_event", header.IdSite, null);

                            var new_transit = new MMTV.RSS.Models.RssTransitEvent
                            {
                                Id = idTransitEvent,
                                TransitId = header.TransitID,
                                StartingDate = header.DateTimeEntry,
                                EndingDate = header.DateTimeExit,
                                TravellingFromEnterToExit = header.IsRunningForward,
                                CarCount = header.CarCount,
                                TagCount = header.TagCount,
                                BogieCount = header.BogieCount,
                                AxleCount = header.AxleCount,
                                PantoCount = header.PantoCount,
                                Direction = GetIdObjectOrientation(header.IsRunningForward),
                                AvgSpeed = header.Speed,
                                AxleCounterWarning = header.AxleCounterWarning,
                                AxleCounterError = header.AxleCounterError,
                                AxleCounterUnderQuality = header.AxleCounterUnderQuality,
                                Video = savedVideo,
                                Notes = null,
                                TooFastAxles = header.AxleTooFast,
                                AdjacentTransit = header.AdjacentTransit,
                                ClassLogs = header.ClassLog
                            };

                            db.Add(new_transit);
                        }

                        importedTransitEventId = idTransitEvent;

                        Int64 idIndexingTable = CommonQueries.Get_Sq_By_SiteAndTable(db, "rss_indexing_table", header.IdSite, null);

                        var new_indexing_table = new MMTV.RSS.Models.RssIndexingTable
                        {
                            Id = idIndexingTable,
                            IdTransitEvent = idTransitEvent,
                            DateEvent = DateOnly.FromDateTime(header.DateTimeEntry),
                            IdSite = header.IdSite,
                            IdSystemType = rSystem.IdSystem,
                            TransitId = header.TransitID
                        };

                        db.Add(new_indexing_table);

                        Int64 idSystemStatus = CommonQueries.Get_Sq_By_SiteAndTable(db, "rss_system_status", header.IdSite, null);

                        var new_system_status = new MMTV.RSS.Models.RssSystemStatus
                        {
                            Id = idSystemStatus,
                            IdTransitEvent = idTransitEvent,
                            IdSystemType = rSystem.IdSystem,
                            IsActive = header.StatusOnTransit,
                            IdStatusOnTransit = header.IdStatusOnTransit
                        };
                        db.Add(new_system_status);
                        db.SaveChanges();
                        m_LogImporter.Info("Transit records saved (transit={0}, eventId={1}, indexingId={2}, statusId={3})",
                            header.TransitID, idTransitEvent, idIndexingTable, idSystemStatus);

                        if (Worker.m_diagnosticEnabled)
                        {
                            String datetimeEntry = header.DateTimeEntry.ToString("yyyyMMdd_HHmmss");
                            String transitID = header.TransitID;
                            String trainCode = firstTrain?.CustomerCode;
                            String siteName = header.Site;

                            string msg = $"In ATIS {siteName} a new transit was measured at {datetimeEntry}";
                            m_diagnostic.EnqueuePresetEvent(m_diagnosticRoot, PresetEventCode.LastTransitDate, transitID, GravityLevels.Info, msg);

                            msg = $"In ATIS {siteName} a new transit was measured at {datetimeEntry} with code {trainCode}";
                            m_diagnostic.EnqueuePresetEvent(m_diagnosticRoot, PresetEventCode.LastTransitCode, transitID, GravityLevels.Info, msg);


                        }

                        // Let's insert all transit measures in the DB
                        // I pass two times the train object because this is a recursive method and the first instance in following calls will be another object.
                        // We need to keep an instance of the train for all recursive calls because we need to retrieve some information from the train object
                        // for the diagnostic

                        sw.Restart();

                        m_LogImporter.Info("Start insertion of train objects");

                        var systemName = ProcessManager.m_RSystem.Name;
                        bool isForecastSystem = string.Equals(systemName, "WPMS", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(systemName, "PMS", StringComparison.OrdinalIgnoreCase);
                        bool nextMaintenanceEnabled = bool.TryParse(
                            m_configuration["RSS-API:NextMaintenance:enabled"],
                            out var configuredNextMaintenanceEnabled)
                            && configuredNextMaintenanceEnabled;

                        foreach (XTrain transitTrain in ProcessManager.m_RSystem.Trains)
                            InsertObject(db, idTransitEvent, idIndexingTable, idSystemStatus, transitTrain.ToRObject());

                        if (isForecastSystem && nextMaintenanceEnabled)
                        {
                            var transitDate = db.RssTransitEvents
                                .Where(item => item.Id == idTransitEvent)
                                .Select(item => item.StartingDate)
                                .FirstOrDefault();
                            if (transitDate.HasValue)
                            {
                                m_LogImporter.Info($"Forecasting => Started (TransitID={ProcessManager.m_RSystem.Header.TransitID})");
                                var forecastTimer = Stopwatch.StartNew();
                                var forecastSucceeded = false;
                                try
                                {
                                    forecastSnapshot = new Trend.TransitForecastService(m_configuration, db).CalculateForImportedTransitWithSnapshot(
                                        systemName,
                                        idTransitEvent,
                                        transitDate.Value);
                                    forecastSucceeded = true;
                                }
                                catch (Exception ex)
                                {
                                    m_LogImporter.Error("Cannot calculate transit forecast: " + ex);
                                }
                                finally
                                {
                                    forecastTimer.Stop();
                                    m_LogImporter.Info($"Forecasting => Finished (TransitID={ProcessManager.m_RSystem.Header.TransitID}, Status={(forecastSucceeded ? "Success" : "Failed")}, ElapsedMs={forecastTimer.Elapsed.TotalMilliseconds:F1})");
                                }
                            }
                        }

                        m_LogImporter.Debug("Time used to import the transit {0} {1} sec", ProcessManager.m_RSystem.Header.TransitID, sw.ElapsedMilliseconds / 1000);


                        transaction.Commit();
                        m_LogImporter.Info("Finished insertion of train objects");

                        // now that transit is inserted in the DB get the number of anomalies for this transit and alert the MID

                        if (Worker.m_diagnosticEnabled)
                        {
                            var transitData = db.RssTransitEvents
                                .Where(item => item.Id == idTransitEvent)
                                .Select(item => new
                                {
                                    item.TransitId,
                                    item.AxleCounterError,
                                    item.AxleCounterWarning,
                                    item.AxleCounterUnderQuality,
                                })
                                .FirstOrDefault();

                            if (transitData != null)
                            {
                                string transitId = transitData.TransitId;

                                if (transitData.AxleCounterError > 0)
                                {
                                    string msg = $"In the transit {transitId} there are {transitData.AxleCounterError} wheelsets with at least one alarm";
                                    m_diagnostic.EnqueuePresetEvent(m_diagnosticRoot, PresetEventCode.MeasureMissingNum, $"{transitId}", GravityLevels.Error, msg);
                                }

                                if (transitData.AxleCounterWarning > 0)
                                {
                                    string msg = $"In the transit {transitId} there are {transitData.AxleCounterWarning} wheelsets with at least one warning";
                                    m_diagnostic.EnqueuePresetEvent(m_diagnosticRoot, PresetEventCode.MeasureMissingNum, $"{transitId}", GravityLevels.Warning, msg);
                                }

                                if (transitData.AxleCounterUnderQuality > 0)
                                {
                                    string msg = $"In the transit {transitId} there are {transitData.AxleCounterUnderQuality} wheelsets with at least one under quality";
                                    m_diagnostic.EnqueuePresetEvent(m_diagnosticRoot, PresetEventCode.MeasureMissingNum, $"{transitId}", GravityLevels.Warning, msg);
                                }
                            }
                        }


                    }
                    catch (Exception ex)
                    {
                        transaction.Rollback();
                        result = false;
                        m_LogImporter.Error("Elaborate 1 => Error : " + ex.ToString());
                    }

                    // generate file with thresholds and PDF report
                    sw.Restart();
                    try
                    {
                        bool forecastEnabled = bool.TryParse(
                            m_configuration["RSS-API:NextMaintenance:enabled"],
                            out var configuredForecastEnabled)
                            && configuredForecastEnabled;
                        if (result
                            && importedTransitEventId.HasValue
                            && (string.Equals(ProcessManager.m_RSystem.Name, "WPMS", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(ProcessManager.m_RSystem.Name, "PMS", StringComparison.OrdinalIgnoreCase))
                            && forecastEnabled)
                        {
                            try
                            {
                                if (forecastSnapshot == null || ProcessManager.ForecastXml == null)
                                {
                                    m_LogImporter.Warn("Forecast snapshot unavailable for transit {0}. XML forecast enrichment skipped.", header.TransitID);
                                }
                                else
                                {
                                    ProcessManager.ForecastXml.FilterEnabledMeasures(RssMeasureType, RSSObjectType, ProcessManager.m_RSystem.IdSystem);
                                    ProcessManager.ForecastXml.Apply(
                                        forecastSnapshot, RssMeasureType,
                                        ProcessManager.m_RSystem.XmlSystemFile, m_LogImporter);
                                }
                            }
                            catch (Exception ex)
                            {
                                m_LogImporter.Error("Cannot enrich measurements XML with forecasts: " + ex);
                            }
                        }

                        if (result)
                        {
                            try
                            {
                                EnrichXMLWithAxleMileage(db, ProcessManager.m_RSystem.XmlSystemFile, ProcessManager.m_RSystem.Header.DateTimeEntry, axleMileages);
                            }
                            catch (Exception ex)
                            {
                                m_LogImporter.Error("Cannot enrich measurements XML with axle mileage: " + ex);
                            }
                        }

                        // replace -1000 in measurements file if this function is enabled
                        if (bool.Parse(m_configuration["RSS-API:Importer:Minus1000AsNan"]))
                        {
                            XDocument doc = XDocument.Load(ProcessManager.m_RSystem.XmlSystemFile);

                            // Replace each text node with value �-1000� with �NaN�
                            foreach (var measure in doc.Descendants("Measure"))
                            {
                                XAttribute? valueAttr = measure.Attribute("Value");
                                if (valueAttr != null && valueAttr.Value == "-1000.00")
                                {
                                    valueAttr.Value = "NaN";
                                }
                            }
                            // Update file
                            doc.Save(ProcessManager.m_RSystem.XmlSystemFile);
                        }

                        var tuple = EnrichXMLWithThresholds(ProcessManager.m_RSystem.XmlSystemFile);

                        string enrichedFile = tuple.Item1;
                        int numberOfWarnings = tuple.Item2;
                        int numberOfAlarms = tuple.Item3;

                        var trasitId = ProcessManager.m_RSystem.Header.TransitID;
                        var siteId = ProcessManager.m_RSystem.Header.IdSite;
                        var systemId = ProcessManager.m_RSystem.IdSystem;
                        var diagnosticTrain = ProcessManager.m_RSystem.Trains?.FirstOrDefault() ?? ProcessManager.m_RSystem.Train;
                        var trainCode = diagnosticTrain?.CustomerCode;
                        var trainId = diagnosticTrain?.Id ?? 0;

                        #region generate PDF report and send the e-mail

                        //initialize mail parameters
                        string mailType = m_configuration["Mail:MAIL_TYPE"] ?? string.Empty;

                        string SMTP_HOST = m_configuration["Mail:SMTP_HOST"] ?? string.Empty;
                        int PORT = int.Parse(m_configuration["Mail:PORT"]);
                        string SENDER = m_configuration["Mail:SENDER"] ?? string.Empty;
                        bool SSL = bool.Parse(m_configuration["Mail:SSL"]);

                        EMailHosting? mh = null;

                        if (mailType == "BASIC_AUTH")
                        {
                            string USER = m_configuration["Mail:USER"] ?? string.Empty;
                            string PSW = m_configuration["Mail:PSW"] ?? string.Empty;

                            mh = new EMailHosting(SMTP_HOST, PORT, USER, PSW, SSL, CommonVariables.MAIL_TIMEOUT);
                        }
                        else if (mailType == "OAUTH2")
                        {
                            string smtpHost = m_configuration["Mail:SMTP_HOST"] ?? string.Empty;
                            int port = int.Parse(m_configuration["Mail:PORT"]);
                            string sender = m_configuration["Mail:SENDER"] ?? string.Empty;
                            bool ssl = bool.Parse(m_configuration["Mail:SSL"]);
                            string user = m_configuration["Mail:USER"] ?? string.Empty;
                            string? tenantId = m_configuration?["Mail:TENANTID"];
                            string? clientId = m_configuration?["Mail:CLIENTID"];
                            string? secretId = m_configuration?["Mail:SECRETID"];

                            if (string.IsNullOrWhiteSpace(tenantId) ||
                                string.IsNullOrWhiteSpace(clientId) ||
                                string.IsNullOrWhiteSpace(secretId))
                            {
                                m_LogImporter.Error("OAuth2 configuration missing. TenantId: {tenantId}, ClientId: {clientId}, SecretId: {secretId}",
                                    tenantId ?? "NULL",
                                    clientId ?? "NULL",
                                    secretId ?? "NULL");
                            }

                            mh = new EMailHosting(user, tenantId, clientId, secretId);
                        }
                        else
                        {
                            m_LogImporter.Error("Invalid mail type login configuration: {mailType}", mailType);
                        }

                        Report rep = new Report(
                            m_configuration["Database:RSSConnectionString"],
                            m_configuration,
                            AppDomain.CurrentDomain.BaseDirectory);

                        // Read global PDF unit conversion setting
                        Dictionary<string, (double factor, double offset, int decimals, string unit)> pdfUnitConversions = null;
                        try
                        {
                            var unitService = new UnitConversionService(m_configuration["Database:RSSConnectionString"]);
                            pdfUnitConversions = unitService.GetGlobalPdfConversionMap();
                        }
                        catch (Exception exUnit)
                        {
                            m_LogImporter.Warn("Could not load global PDF unit conversions, using default (mm): {0}", exUnit.Message);
                        }

                        string reportFinalString = "";
                        string systemName = ProcessManager.m_RSystem.Name;
                        string configValue = m_configuration["RSS-API:Importer:CREATE_PDF_REPORT"]!;
                        #endregion

                        try
                        {
                            switch (systemName)
                            {
                                case "SWMS" when configValue.Contains("SWMS:1"):
                                    reportFinalString = rep.GenerateSWMSReport(enrichedFile, "EN")
                                        .Replace("_with_GT_SWMS.pdf", ".pdf");
                                    break;

                                case "BMS" when configValue.Contains("BMS:1"):
                                    reportFinalString = rep.GenerateBMSReportP575(enrichedFile, "EN")
                                        .Replace("__BMS.pdf", ".pdf");
                                    break;

                                case "WPMS" when configValue.Contains("WPMS:1"):
                                    reportFinalString = (pdfUnitConversions != null && pdfUnitConversions.Count > 0)
                                        ? rep.GenerateWPMSReport(enrichedFile, pdfUnitConversions, "EN")
                                            .Replace("_with_WPMS.pdf", ".pdf")
                                        : rep.GenerateWPMSReport(enrichedFile, "EN")
                                            .Replace("_with_WPMS.pdf", ".pdf");
                                    break;

                                case "WSIS" when configValue.Contains("WSIS:1"):
                                    reportFinalString = rep.GenerateWSISReport(enrichedFile, "EN")
                                        .Replace("_with_WSIS.pdf", ".pdf");
                                    break;

                                case "HBD" when configValue.Contains("HBD:1"):
                                    reportFinalString = rep.GenerateHBDReport(enrichedFile, "EN")
                                        .Replace("_with_HBD.pdf", ".pdf");
                                    break;
                            }
                        }
                        catch (Exception ex)
                        {
                            m_LogImporter.Error($"Error generating report for system {systemName}: {ex.ToString()}");
                        }
                        // Insert mail addresses in this list to send the report if needed.
                        // Send only if mail client was correctly initialized.
                        if (mh != null)
                        {
                            new TransitMailProcessor(db, m_configuration).VerifyParameterMail(siteId, systemId, systemName, trasitId, trainId, trainCode, mh, reportFinalString);
                        }
                        else
                        {
                            m_LogImporter.Warn($"Mail processor unavailable; skipping mail send. TransitId={trasitId}");
                        }
                    }
                    catch (Exception ex)
                    {
                        m_LogImporter.Error("Elaborate 2 => Error : " + ex.ToString() + (ex.InnerException != null ? " - Other : " + ex.InnerException.Message : ""));
                    }
                    m_LogImporter.Debug("Time used to generate PDF REPORT {0} {1} sec", ProcessManager.m_RSystem.Header.TransitID, sw.ElapsedMilliseconds / 1000);
                }
            }
            catch (Exception ex)
            {
                result = false;
                m_LogImporter.Error("Elaborate => 3 Error : " + ex.ToString() + (ex.InnerException != null ? " - Other : " + ex.InnerException.Message : ""));
            }

            m_LogImporter.Info("Elaborate => End > Result : " + result);
            return result;
        }

        public void Dispose()
        {

            GC.SuppressFinalize(this);
        }

        private Int64 GetIdSystem(string Name)
        {
            return String.IsNullOrEmpty(Name)
                ? 0
                : RssSystem.FirstOrDefault(system => system.InternalSystem == Name)?.Id ?? 0;
        }

        private Int64 GetIdSite(string Site)
        {
            return String.IsNullOrEmpty(Site)
                ? 0
                : RssSite.FirstOrDefault(site => site.InternalSite == Site)?.Id ?? 0;
        }

        private Int64 GetStatusOnTransit(Int32 StatusCode)
        {
            return RssStatusOnTransitType.FirstOrDefault(status => status.Code == StatusCode)?.Id ?? 0;
        }

        private Int64 GetIdTag(string Tag)
        {
            return String.IsNullOrEmpty(Tag)
                ? 0
                : RssTags.FirstOrDefault(tag => tag.Tid == Tag)?.Id ?? 0;
        }

        private Int64 GetIdObjectType(string Name)
        {
            return String.IsNullOrEmpty(Name)
                ? 0
                : RSSObjectType.FirstOrDefault(type => type.InternalObjectType == Name || type.UserObjectType == Name)?.Id ?? 0;
        }

        private Int64 GetIdModelType(Int64 IdObjectType, string Model)
        {
            if (IdObjectType <= 0 || String.IsNullOrEmpty(Model))
            {
                return 1;
            }

            return RSSModel.FirstOrDefault(model => model.IdTypes == IdObjectType && model.InternalModel == Model)?.Id ?? 1;
        }

        private Int64 GetIdLayoutPositionType(string LayoutPosition, Int64 IdObjectType)
        {
            return String.IsNullOrEmpty(LayoutPosition)
                ? 0
                : RssLayoutPositionType.FirstOrDefault(position =>
                    position.InternalLayoutPosition == LayoutPosition && position.IdTypes == IdObjectType)?.Id ?? 0;
        }

        private Int64 GetIdType(string Name, string Type)
        {
            Int64 result = default(Int32);

            if (!String.IsNullOrEmpty(Name) && !String.IsNullOrEmpty(Type))
            {
                result = RSSObjectType.FirstOrDefault(objectType => objectType.InternalObjectType == Type)?.Id ?? 0;
            }
            else
            {
                if (!String.IsNullOrEmpty(Name))
                    result = GetIdObjectType(Name);
                else
                    if (!String.IsNullOrEmpty(Type))
                        result = GetIdObjectType(Type);
            }

            return result;
        }

        private Int64 GetIdMeasureType(string MeasureType, Int64? IdObjectType, Int64 SystemId)
        {
            Int64 result = default;

            if (!String.IsNullOrEmpty(MeasureType) && IdObjectType != null)
            {
                result = RssMeasureType.FirstOrDefault(measureType =>
                    measureType.IdObjectType == IdObjectType
                    && measureType.InternalMeasureType == MeasureType
                    && measureType.IdSystemType == SystemId)?.Id ?? 0;
            }

            return result;
        }

        /// <summary>
        /// Return the tolerance ID
        /// </summary>
        private Int64 GetIdTolerance(Int64 IdMeasureType, Int64? IdModelType, double Value, string ToleranceCode)
        {
            Int64 result = default;
            try
            {
                if (ProcessManager.m_RSystem.Name.Equals("HBD") && !string.IsNullOrEmpty(ToleranceCode))
                {
                    // HBD with ToleranceCode already present in XML: look up by code
                    var qry = (
                        from rt in RssTolerance
                        join rgt in RssGroupTolerance on rt.IdGroupTolerance equals rgt.Id
                        join rmt in RssMeasureType on rt.IdMeasureType equals rmt.Id
                        join rm in RSSModel on rt.IdModelType equals rm.Id
                        where rgt.InternalCode == ToleranceCode
                              && rmt.Id == IdMeasureType
                              && rm.Id == IdModelType
                              && rt.IsValid == true
                        select rt.Id
                    );

                    var ret = qry.ToList();

                    if (ret.Count() == 1)
                    {
                        result = ret[0];
                    }
                    else if (ret.Count() > 1)
                    {
                        m_LogImporter.Error($"Error: Multiple tolerance found for ToleranceCode: {ToleranceCode}, IdMeasureType: {IdMeasureType}, IdModelType: {IdModelType}");
                    }
                    else if (ret.Count() == 0)
                    {
                        // default threshold
                        result = 0; // hardcoded
                    }
                    else
                    {
                        m_LogImporter.Error($"Error: Not unique tolerance found for ToleranceCode: {ToleranceCode}, IdMeasureType: {IdMeasureType}, IdModelType: {IdModelType}");
                    }
                }
                else
                {
                    // Non-HBD systems, or HBD without ToleranceCode in XML: use range-based lookup
                    Int64 idGroupTolerance = RssGroupTolerance.First(where => where.InternalCode == "NO_RANGE").Id;
                    result = RssTolerance.First(where => where.Id == idGroupTolerance).Id;

                    if (IdMeasureType > 0 && IdModelType != null)
                    {
                        var matchingTolerance = RssTolerance.FirstOrDefault(where =>
                            where.IdMeasureType == IdMeasureType &&
                            where.IdModelType == IdModelType &&
                            where.IsValid == true &&
                            where.MinValue <= Value &&
                            where.MaxValue > Value);
                        if (matchingTolerance != null)
                            result = matchingTolerance.Id;
                    }
                }
            }
            catch (Exception ex)
            {
                m_LogImporter.Error(String.Format(
                    "Function error (GetIdTolerance): {0} [Additional data (parameters -> IdMeasureType/IdModelType/Value/ToleranceCode) :{1}/{2}/{3}/{4}]",
                    ex.ToString(), IdMeasureType, IdModelType ?? -1, Value, ToleranceCode));
                throw;
            }

            return result;
        }


        /// <summary>
        /// Return the direction ID
        /// </summary>
        private Int16 GetIdObjectOrientation(bool IsRunningForward)
        {
            Int16 result = default;
            try
            {
                result = RssObjectOrientation.Where(where => where.Orientation == (IsRunningForward ? "Forward" : "Backward")).First().Id;
            }
            catch (Exception ex)
            {
                m_LogImporter.Error(String.Format("Function error (GetIdObjectOrientation): {0} [Additional data (parameters -> IsRunningForward): {1}]", ex.ToString(), IsRunningForward));
                throw;
            }
            return result;
        }

        private sealed class CompletionLookupCache
        {
            private readonly ProcessDb _owner;
            private readonly Dictionary<string, long> _tagIds = new(StringComparer.Ordinal);
            private readonly Dictionary<string, long> _objectTypeIds = new(StringComparer.Ordinal);
            private readonly Dictionary<(long ObjectTypeId, string Model), long> _modelIds = new();
            private readonly Dictionary<(long ObjectTypeId, string Position), long> _positionIds = new();
            private readonly Dictionary<(string Measure, long? ObjectTypeId, long SystemId), long> _measureTypeIds = new();

            public CompletionLookupCache(ProcessDb owner)
            {
                _owner = owner;
            }

            public long GetTagId(string? tag) => GetOrAdd(_tagIds, tag ?? string.Empty, () => _owner.GetIdTag(tag ?? string.Empty));

            public long GetObjectTypeId(string? name) => GetOrAdd(
                _objectTypeIds,
                name ?? string.Empty,
                () => _owner.GetIdObjectType(name ?? string.Empty));

            public long GetModelTypeId(long objectTypeId, string? model) => GetOrAdd(
                _modelIds,
                (objectTypeId, model ?? string.Empty),
                () => _owner.GetIdModelType(objectTypeId, model ?? string.Empty));

            public long GetPositionTypeId(string? position, long objectTypeId) => GetOrAdd(
                _positionIds,
                (objectTypeId, position ?? string.Empty),
                () => _owner.GetIdLayoutPositionType(position ?? string.Empty, objectTypeId));

            public long GetMeasureTypeId(string? measure, long? objectTypeId, long systemId) => GetOrAdd(
                _measureTypeIds,
                (measure ?? string.Empty, objectTypeId, systemId),
                () => _owner.GetIdMeasureType(measure ?? string.Empty, objectTypeId, systemId));

            private static long GetOrAdd<TKey>(Dictionary<TKey, long> cache, TKey key, Func<long> lookup)
                where TKey : notnull
            {
                if (!cache.TryGetValue(key, out var value))
                {
                    value = lookup();
                    cache.Add(key, value);
                }

                return value;
            }
        }

        private XTObject CompleteObject(XTObject xtObject, CompletionLookupCache lookupCache)
        {
            try
            {
                xtObject.IdTag = lookupCache.GetTagId(xtObject.Tag);
                xtObject.IdObjectType = lookupCache.GetObjectTypeId(xtObject.Type);
                xtObject.IdModelType = lookupCache.GetModelTypeId(xtObject.IdObjectType, xtObject.Model);
                xtObject.PositionID = lookupCache.GetPositionTypeId(xtObject.LayoutPosition, xtObject.IdObjectType);

                List<XComponent> tempXComponents = xtObject.Components;
                foreach (XComponent xComp in tempXComponents)
                    CompleteComponent(xComp, xtObject, lookupCache);

                List<XTObject> tempXtObjects = xtObject.Objects;
                foreach (XTObject xtObj in tempXtObjects)
                    CompleteObject(xtObj, lookupCache);
            }
            catch (Exception ex)
            {
                m_LogImporter.Error("Error in CompleteObject. Input parameters (xtObject) " + xtObject + " exception: " + ex);
                throw;
            }

            return xtObject;
        }

        private XComponent CompleteComponent(XComponent xComponent, XTObject xObject, CompletionLookupCache lookupCache)
        {
            try
            {
                if (xComponent.mileage == 0 && xObject != null && xObject.milleage > 0)
                    xComponent.mileage = xObject.milleage;

                xComponent.IdTag = lookupCache.GetTagId(xComponent.Tag);

                Int64 IdObjectType = lookupCache.GetObjectTypeId(xComponent.Type);
                Int64? IdModelType = lookupCache.GetModelTypeId(IdObjectType, xComponent.Model);
                xComponent.IdObjectType = IdObjectType;
                xComponent.IdModelType = IdModelType;

                Int64 IdLayoutPositionType = lookupCache.GetPositionTypeId(xComponent.LayoutPosition, (Int32)IdObjectType);
                xComponent.PositionID = IdLayoutPositionType;

                Int64 IdSystemPosition = lookupCache.GetPositionTypeId(xComponent.SystemPosition, (Int32)IdObjectType);
                xComponent.IdSystemPosition = IdSystemPosition;

                foreach (XMeasure xMeasure in xComponent.Measures)
                {
                    xMeasure.IdMeasureType = lookupCache.GetMeasureTypeId(
                        xMeasure.Name,
                        IdObjectType,
                        ProcessManager.m_RSystem.IdSystem);
                    xMeasure.IdObjectType = IdObjectType;
                    xMeasure.IdModelType = IdModelType;
                    xMeasure.IdTolerance = GetIdTolerance(xMeasure.IdMeasureType, xMeasure.IdModelType, xMeasure.Value, xMeasure.ToleranceCode);
                }
            }
            catch (Exception ex)
            {
                m_LogImporter.Error(ex);
                m_LogImporter.Error("Error in CompleteComponent. Input parameters (xComponent, xObject) " + xComponent + " " + xObject);
                throw;
            }

            return xComponent;
        }

        /// <summary>
        /// This method calculates the number of axles that have at least one error, warning or under quality
        /// </summary>
        private void CountAnomaliesOnWheelsets(RSS_Context db)
        {
            long idTypeCar = GetIdObjectType("Car");
            long idTypeBogie = GetIdObjectType("Bogie");
            long idTypeAxle = GetIdObjectType("Axle");
            long idTypePanto = GetIdObjectType("Pantograph");

            long idStatusWarning = RssGroupTolerance.Where(where => where.InternalCode.ToUpper() == "WARNING").First().Id;
            long idStatusAlarm = RssGroupTolerance.Where(where => where.InternalCode.ToUpper() == "ALARM").First().Id;

            bool useAlarmAndWarningUQ = bool.Parse(m_configuration["RSS-API:CONSIDER_ALARM_AND_WARNING_UQ"]);

            var toleranceGroups = new Dictionary<long, int>();
            var carMeasureTypes = new Dictionary<long, MMTV.RSS.Models.RssMeasureType?>();
            var axleMeasureTypes = new Dictionary<(string Name, string Type), List<MMTV.RSS.Models.RssMeasureType>>();

            int GetToleranceGroup(long toleranceId)
            {
                if (!toleranceGroups.TryGetValue(toleranceId, out var groupId))
                {
                    groupId = RssTolerance.First(tolerance => tolerance.Id == toleranceId).IdGroupTolerance;
                    toleranceGroups.Add(toleranceId, groupId);
                }
                return groupId;
            }

            // evaluate components of cars (cars can have pantographs)
            ProcessManager.m_RSystem.Trains.SelectMany(train => train.Objects).Where(where => where.IdObjectType == idTypeCar)
            .ToList().ForEach(car =>
            {
                if (car.Components != null && car.Components.Count > 0)
                {
                    car.Components.ForEach(comp => comp.Measures.ForEach(measure =>
                    {
                        long idGroupTolerance = GetToleranceGroup(measure.IdTolerance);

                        // Check if this measure is enabled. it is enabled consider its alarms in the total amount (tot alarms for each axle)
                        if (!carMeasureTypes.TryGetValue(measure.IdMeasureType, out var measureType))
                        {
                            measureType = RssMeasureType.FirstOrDefault(mt => mt.Id == measure.IdMeasureType);
                            carMeasureTypes.Add(measure.IdMeasureType, measureType);
                        }
                        if (measureType != null)
                        {
                            // count warnings and alarms
                            if (
                                !(measure.Value == -1000 ||
                                  (!useAlarmAndWarningUQ && measure.Quality < m_goodQualityLevel))
                                && measureType.Enabled
                            )
                            {
                                if (idGroupTolerance == idStatusWarning)
                                {
                                    StatusManager.SetWarning("panto_" + comp.AbsNumber);
                                }
                                else if (idGroupTolerance == idStatusAlarm)
                                {
                                    StatusManager.SetAlarm("panto_" + comp.AbsNumber);
                                }
                            }

                            // count under quality
                            if (measure.Quality < m_goodQualityLevel
                                && measureType.Enabled
                                )
                            {
                                StatusManager.SetUnderQuality("panto_" + comp.AbsNumber);
                            }
                        }
                        else
                        {
                            m_LogImporter.Debug("This measure cannot be handled: " + measure.Name);
                        }
                    }));
                }


                // evaluate components of axle (discs wheels etc)
                car.Objects.Where(where => where.IdObjectType == idTypeBogie)
                .ToList().ForEach(bogie =>
                {
                    bogie.Objects.Where(where => where.IdObjectType == idTypeAxle)
                    .ToList().ForEach(axle =>
                    {
                        if (axle.Components != null && axle.Components.Count > 0)
                        {
                            axle.Components.ForEach(comp => comp.Measures.ForEach(measure =>
                            {
                                long idGroupTolerance = GetToleranceGroup(measure.IdTolerance);

                                // Check if this measure is enabled. it is enabled consider its alarms in the total amount (tot alarms for each axle)
                                var measureKey = (measure.Name, comp.Type);
                                if (!axleMeasureTypes.TryGetValue(measureKey, out var measureTypes))
                                {
                                    measureTypes = (from mt in db.RssMeasureTypes
                                                    join t in db.RssTypes on mt.IdObjectType equals t.Id
                                                    join s in db.RssSystemTypes on mt.IdSystemType equals s.Id
                                                    where
                                                    mt.InternalMeasureType == measure.Name
                                                    && t.InternalObjectType == comp.Type
                                                    && s.InternalSystem == ProcessManager.m_RSystem.Name
                                                    select mt
                                                   ).ToList();
                                    axleMeasureTypes.Add(measureKey, measureTypes);
                                }


                                if (measureTypes.Count() == 1)
                                {
                                    var measureType = measureTypes.First();

                                    // count warnings and alarms
                                    if (!(measure.Value == -1000 || (!useAlarmAndWarningUQ && measure.Quality < m_goodQualityLevel))
                                        && !measure.Name.Equals("Axle_Speed")
                                        && measureType.Enabled
                                        )
                                    {
                                        if (idGroupTolerance == idStatusWarning)
                                        {
                                            StatusManager.SetWarning(axle.AbsNumber);
                                        }
                                        else if (idGroupTolerance == idStatusAlarm)
                                        {
                                            StatusManager.SetAlarm(axle.AbsNumber);
                                        }
                                    }

                                    // count under quality
                                    if (measure.Quality < m_goodQualityLevel
                                        && !measure.Name.Equals("Axle_Speed")
                                        && measureType.Enabled
                                        )
                                    {
                                        StatusManager.SetUnderQuality(axle.AbsNumber);
                                    }
                                }
                                else if (measureTypes.Count() > 1)
                                {
                                    m_LogImporter.Error("This measure is not unique: " + measure.Name);
                                }
                                else
                                {
                                    m_LogImporter.Debug("This measure does not exists in the DB: " + measure.Name);
                                }

                                // axle speed is a special measure. It should be present always, for this reason it is treated alone.
                                if (measure.Name.Equals("Axle_Speed") && (idGroupTolerance == idStatusWarning || idGroupTolerance == idStatusAlarm))
                                {
                                    StatusManager.SetAxleTooFast(axle.AbsNumber);
                                }
                            }));
                        }
                    });
                });
            });


            ProcessManager.m_RSystem.Header.AxleCounterWarning = StatusManager.WarningCount;
            ProcessManager.m_RSystem.Header.AxleCounterError = StatusManager.AlarmCount;
            ProcessManager.m_RSystem.Header.AxleCounterUnderQuality = StatusManager.UnderQualityCount;
            ProcessManager.m_RSystem.Header.AxleTooFast = StatusManager.AxlesTooFast;

            StatusManager.Reset();
        }

        /// <summary>
        /// This method calculates the number of errors warnings or under qualities above an object.
        /// i.e. a bogie will have as number of errors the sum of errors of its wheels plus the sum of errors of it axles.
        /// </summary>
        private void EnrichObjectsWithErrorsWarningsUnderQualities()
        {
            int alarms = 0;
            int warnings = 0;
            int under_quality = 0;
            var enabledMeasureTypes = new Dictionary<string, bool>(StringComparer.Ordinal);
            var toleranceTypes = new Dictionary<long, string>();

            foreach (XTrain train in ProcessManager.m_RSystem.Trains)
            {
                int trainAlarms = 0;
                int trainWarnings = 0;
                int trainUnderQuality = 0;

                foreach (XTObject obj in train.Objects)
                {
                    var ret = EnrichObjectsWithErrorsWarningsUnderQualities_recursive(
                        obj,
                        enabledMeasureTypes,
                        toleranceTypes);

                    obj.tot_alarms = ret.Item1;
                    obj.tot_warnings = ret.Item2;
                    obj.tot_under_quality = ret.Item3;

                    trainAlarms += ret.Item1;
                    trainWarnings += ret.Item2;
                    trainUnderQuality += ret.Item3;
                }

                train.tot_alarms = trainAlarms;
                train.tot_warnings = trainWarnings;
                train.tot_under_quality = trainUnderQuality;
            }
        }

        private Tuple<int, int, int> EnrichObjectsWithErrorsWarningsUnderQualities_recursive(
            XTObject elem,
            Dictionary<string, bool>? enabledMeasureTypes = null,
            Dictionary<long, string>? toleranceTypes = null)
        {
            enabledMeasureTypes ??= new Dictionary<string, bool>(StringComparer.Ordinal);
            toleranceTypes ??= new Dictionary<long, string>();
            int alarms = 0;
            int warnings = 0;
            int under_quality = 0;

            // check if there descendant that are objects
            foreach (XTObject obj in elem.Objects)
            {
                var ret = EnrichObjectsWithErrorsWarningsUnderQualities_recursive(obj, enabledMeasureTypes, toleranceTypes);

                obj.tot_alarms = ret.Item1;
                obj.tot_warnings = ret.Item2;
                obj.tot_under_quality = ret.Item3;

                alarms += ret.Item1;
                warnings += ret.Item2;
                under_quality += ret.Item3;
            }

            // check if there descendant that are components
            foreach (XComponent comp in elem.Components)
            {
                int comp_tot_alarms = 0;
                int comp_tot_warnings = 0;
                int comp_tot_under_quality = 0;

                foreach (XMeasure m in comp.Measures)
                {
                    // verify if the measure we are considering is enabled
                    bool enabled;
                    if (m.Name == null || !enabledMeasureTypes.TryGetValue(m.Name, out enabled))
                    {
                        enabled = (from mt in RssMeasureType
                                   where mt.Enabled == true
                                   && mt.InternalMeasureType.Equals(m.Name)
                                   select mt
                                   ).Count() > 0;
                        if (m.Name != null)
                            enabledMeasureTypes.Add(m.Name, enabled);
                    }

                    if (enabled)
                    {
                        //evaluate if we have to consider measures equals to -1000
                        if (m.Quality < m_goodQualityLevel
                            && !m.Name!.Equals("Axle_Speed"))
                        {
                            comp_tot_under_quality += 1;
                        }

                        if (m.Value != m_invalidMeasureValue && !m.Name!.Equals("Axle_Speed"))
                        {
                            if (!toleranceTypes.TryGetValue(m.IdTolerance, out var threshold))
                            {
                                threshold = GetToleranceType(m.IdTolerance);
                                toleranceTypes.Add(m.IdTolerance, threshold);
                            }
                            if (threshold.Equals("WARNING"))
                            {
                                comp_tot_warnings += 1;
                            }
                            else if (threshold.Equals("ALARM"))
                            {
                                comp_tot_alarms += 1;
                            }
                        }

                    }
                }

                // A components cannot have children. So update its tot_alarms, tot_warnigs and tot_under_quality here
                comp.tot_alarms = comp_tot_alarms;
                comp.tot_warnings = comp_tot_warnings;
                comp.tot_under_quality = comp_tot_under_quality;

                // update total counters
                alarms += comp_tot_alarms;
                warnings += comp_tot_warnings;
                under_quality += comp_tot_under_quality;
            }

            return Tuple.Create(alarms, warnings, under_quality);
        }

        /// <summary>
        /// This method receives in input a tolerance Id and it returns its type (NO_RANGE, OK, WARNING, ALARM)
        /// </summary>
        /// <param name="id_tolerance"></param>
        /// <returns></returns>
        private string GetToleranceType(Int64 id_tolerance)
        {
            int id_group_tol = RssTolerance.Where(tollerance => tollerance.Id == id_tolerance).First().IdGroupTolerance;
            return RssGroupTolerance.Where(groupTol => groupTol.Id == id_group_tol).First().InternalCode;
        }

        private Int64 InsertObject(MMTV.RSS.Models.RSS_Context db, Int64 IdTransitEvent, Int64 IdIndexingTable, Int64 IdSystemStatus,
            XTObject xtObject, Int64? IdParent = null)
        {
            var objectNodes = new List<(XTObject Object, int? ParentIndex)>();
            var pendingObjects = new Stack<(XTObject Object, int? ParentIndex)>();
            pendingObjects.Push((xtObject, null));

            while (pendingObjects.Count > 0)
            {
                var (currentObject, parentIndex) = pendingObjects.Pop();
                var currentIndex = objectNodes.Count;
                objectNodes.Add((currentObject, parentIndex));

                for (var childIndex = currentObject.Objects.Count - 1; childIndex >= 0; childIndex--)
                {
                    pendingObjects.Push((currentObject.Objects[childIndex], currentIndex));
                }
            }

            var childrenByObjectIndex = Enumerable.Range(0, objectNodes.Count)
                .Select(_ => new List<int>())
                .ToArray();
            for (var index = 0; index < objectNodes.Count; index++)
            {
                if (objectNodes[index].ParentIndex is int parentIndex)
                {
                    childrenByObjectIndex[parentIndex].Add(index);
                }
            }

            var postOrderIndexes = new List<int>(objectNodes.Count);
            var objectIdAssignments = new List<(int ObjectIndex, int? ComponentIndex)>();
            var traversal = new Stack<(int Index, bool Expanded)>();
            traversal.Push((0, false));
            while (traversal.Count > 0)
            {
                var (index, expanded) = traversal.Pop();
                if (expanded)
                {
                    postOrderIndexes.Add(index);
                    for (var componentIndex = 0; componentIndex < objectNodes[index].Object.Components.Count; componentIndex++)
                    {
                        objectIdAssignments.Add((index, componentIndex));
                    }
                    continue;
                }

                objectIdAssignments.Add((index, null));
                traversal.Push((index, true));
                for (var childIndex = childrenByObjectIndex[index].Count - 1; childIndex >= 0; childIndex--)
                {
                    traversal.Push((childrenByObjectIndex[index][childIndex], false));
                }
            }

            var siteId = ProcessManager.m_RSystem.Header.IdSite;
            var allocatedObjectIds = CommonQueries.Get_Sqs_By_SiteAndTable(
                db,
                "rss_objects",
                siteId,
                objectIdAssignments.Count);
            var objectIds = new long[objectNodes.Count];
            var componentObjectIds = objectNodes
                .Select(node => new long[node.Object.Components.Count])
                .ToArray();
            for (var index = 0; index < objectIdAssignments.Count; index++)
            {
                var assignment = objectIdAssignments[index];
                if (assignment.ComponentIndex is int componentIndex)
                {
                    componentObjectIds[assignment.ObjectIndex][componentIndex] = allocatedObjectIds[index];
                }
                else
                {
                    objectIds[assignment.ObjectIndex] = allocatedObjectIds[index];
                }
            }

            var objectRows = new List<MMTV.RSS.Models.RssObject>(objectNodes.Count);
            var indexingObjectIndexes = new List<int>();

            for (var index = 0; index < objectNodes.Count; index++)
            {
                var source = objectNodes[index].Object;
                var parentId = objectNodes[index].ParentIndex is int parentIndex
                    ? objectIds[parentIndex]
                    : IdParent;
                objectRows.Add(new MMTV.RSS.Models.RssObject
                {
                    Id = objectIds[index],
                    IdTypes = source.IdObjectType,
                    IdParent = parentId,
                    IdObjectsRegistry = source.Id,
                    IdOrientation = GetIdObjectOrientation(source.Forward),
                    IsComponent = false,
                    IdTransitEvent = IdTransitEvent,
                    AbsNumber = source.AbsNumber,
                    IdPosition = source.PositionID == 0 ? null : source.PositionID,
                    IdModel = source.IdModelType,
                    IdSystemPosition = null,
                    XmlNames = source.xml_names,
                    TotAlarms = source.tot_alarms,
                    TotWarnings = source.tot_warnings,
                    TotUnderQuality = source.tot_under_quality,
                    Mileage = source.milleage,
                });

                if (source.Id > 0)
                {
                    indexingObjectIndexes.Add(index);
                }
            }

            var indexingObjectIds = CommonQueries.Get_Sqs_By_SiteAndTable(
                db,
                "rss_indexing_objects",
                siteId,
                indexingObjectIndexes.Count);
            var indexingObjectRows = indexingObjectIndexes
                .Select((objectIndex, indexingIndex) => new MMTV.RSS.Models.RssIndexingObject
                {
                    Id = indexingObjectIds[indexingIndex],
                    IdIndexingTable = IdIndexingTable,
                    IdObjectsRegistry = objectNodes[objectIndex].Object.Id,
                })
                .ToList();

            db.RssObjects.AddRange(objectRows);
            db.RssIndexingObjects.AddRange(indexingObjectRows);
            db.SaveChanges();
            m_LogImporter.Debug("rss_objects_INSERT finished. Objects={0}", objectRows.Count);
            m_LogImporter.Debug("rss_indexing_objects_INSERT finished. Objects={0}", indexingObjectRows.Count);
            m_LogImporter.Debug("All objects inserted");

            var parentObjectIds = objectIds.ToHashSet();
            var childrenByObjectId = objectRows
                .Where(child => child.IdParent.HasValue && parentObjectIds.Contains(child.IdParent.Value))
                .GroupBy(child => child.IdParent!.Value)
                .ToDictionary(group => group.Key, group => group.ToList());

            foreach (var index in postOrderIndexes)
            {
                for (var componentIndex = 0; componentIndex < objectNodes[index].Object.Components.Count; componentIndex++)
                {
                    var componentObject = InsertComponent(
                        db,
                        IdTransitEvent,
                        IdIndexingTable,
                        IdSystemStatus,
                        objectNodes[index].Object.Components[componentIndex],
                        objectIds[index],
                        componentObjectIds[index][componentIndex]);
                    if (!childrenByObjectId.TryGetValue(objectIds[index], out var childRows))
                    {
                        childRows = new List<MMTV.RSS.Models.RssObject>();
                        childrenByObjectId[objectIds[index]] = childRows;
                    }
                    childRows.Add(componentObject);
                }

                System.DateTime? endOfLifeTime = System.DateTime.MaxValue;
                double? endOfLifeSpace = double.MaxValue;
                if (childrenByObjectId.TryGetValue(objectIds[index], out var children))
                {
                    foreach (var child in children)
                    {
                        if (child.EndOfLifeTime < endOfLifeTime)
                        {
                            endOfLifeTime = child.EndOfLifeTime;
                        }

                        if (child.EndOfLifeSpace < endOfLifeSpace)
                        {
                            endOfLifeSpace = child.EndOfLifeSpace;
                        }
                    }
                }

                objectRows[index].EndOfLifeTime = endOfLifeTime;
                objectRows[index].EndOfLifeSpace = endOfLifeSpace;
            }

            db.SaveChanges();
            return objectIds[0];
        }

        /// <summary>
        /// This method insert in the DB a component (wheel, pad, etc), its measures, its additional data and its defects with defect properties.
        /// </summary>
        /// <param name="atdConn"></param>
        /// <param name="IdTransitEvent"></param>
        /// <param name="IdIndexingTable"></param>
        /// <param name="IdSystemStatus"></param>
        /// <param name="xComponent"></param>
        /// <param name="IdParent"></param>
        /// <returns></returns>
        private MMTV.RSS.Models.RssObject InsertComponent(
            MMTV.RSS.Models.RSS_Context db,
            Int64 IdTransitEvent,
            Int64 IdIndexingTable,
            Int64 IdSystemStatus,
            XComponent xComponent,
            Int64? IdParent,
            Int64? preallocatedObjectId = null
        )
        {
            Int32 codeGroup = CodeGroupNext;
            m_LogImporter.Debug("CodeGroup  {0}", codeGroup);

            Int64 idObject = preallocatedObjectId
                ?? CommonQueries.Get_Sq_By_SiteAndTable(db, "rss_objects", ProcessManager.m_RSystem.Header.IdSite, null);

            m_LogImporter.Debug("Insert object with idObject = {0}", idObject);

            var new_object = new MMTV.RSS.Models.RssObject
            {
                Id = idObject,
                IdTypes = xComponent.IdObjectType,
                IdParent = IdParent,
                IdObjectsRegistry = xComponent.Id,
                IdOrientation = GetIdObjectOrientation(ProcessManager.m_RSystem.Header.IsRunningForward),
                IsComponent = true,
                IdTransitEvent = IdTransitEvent,
                AbsNumber = xComponent.AbsNumber,
                IdPosition = xComponent.PositionID,
                IdModel = xComponent.IdModelType,
                IdSystemPosition = xComponent.IdSystemPosition,
                XmlNames = xComponent.xml_names,
                TotAlarms = xComponent.tot_alarms,
                TotWarnings = xComponent.tot_warnings,
                TotUnderQuality = xComponent.tot_under_quality,
                Mileage = xComponent.mileage,
                EndOfLifeSpace = -1 // this value shall be calculated once the object is inserted
            };

            db.Add(new_object);
            db.SaveChanges();

            m_LogImporter.Debug("Insert RSS_Objects_INSERT finished");

            var measures = xComponent.Measures
                .Where(measure => measure.IdMeasureType > 0)
                .ToList();
            var measureIds = CommonQueries.Get_Sqs_By_SiteAndTable(
                db,
                "rss_measures",
                ProcessManager.m_RSystem.Header.IdSite,
                measures.Count);
            var measureRows = new List<MMTV.RSS.Models.RssMeasure>(measures.Count);
            for (var measureIndex = 0; measureIndex < measures.Count; measureIndex++)
            {
                var measure = measures[measureIndex];
                try
                {
                    if (bool.Parse(m_configuration["RSS-API:Importer:Minus1000AsNan"]) && measure.Value == -1000)
                    {
                        measure.Value = double.NaN;
                    }

                    measureRows.Add(new MMTV.RSS.Models.RssMeasure
                    {
                        Id = measureIds[measureIndex],
                        IdIndexingTable = IdIndexingTable,
                        IdMeasureType = measure.IdMeasureType,
                        Value = measure.Value,
                        ValueStr = measure.ValueStr,
                        IdError = 0,
                        IdObject = idObject,
                        IsValid = true,
                        ReliabilityIndex = measure.Quality,
                        IdSystemStatus = IdSystemStatus,
                        IdTolerance = measure.IdTolerance,
                        IdTransitEvent = IdTransitEvent,
                        CodeGroup = codeGroup,
                        GroupMeasures = measure.GroupMeasures,
                    });
                }
                catch (Exception ex)
                {
                    m_LogImporter.Error(String.Format("Error (InsertComponent): {0}", ex.ToString()));
                    throw;
                }
            }

            if (measureRows.Count > 0)
            {
                try
                {
                    db.RssMeasures.AddRange(measureRows);
                    db.SaveChanges();
                }
                catch (Exception ex)
                {
                    m_LogImporter.Error(String.Format("Error (InsertComponent): {0}", ex.ToString()));
                    throw;
                }
            }

            m_LogImporter.Debug($"Start inserting {xComponent.Defects.Count} defects for object {new_object.Id}");

            foreach (var defect in xComponent.Defects)
            {
                try
                {
                    var new_defect = new MMTV.RSS.Models.RssDefect
                    {
                        Counter = defect.Counter,
                        ExternalId = defect.Id,
                        IdObject = new_object.Id
                    };

                    db.Add(new_defect);
                    db.SaveChanges();

                    foreach (var defectProperty in defect.Properties)
                    {
                        try
                        {
                            var new_defect_property = new MMTV.RSS.Models.RssDefectProperty
                            {
                                IdDefect = new_defect.Id,
                                Name = defectProperty.Name,
                                Value = defectProperty.Value,
                            };

                            db.Add(new_defect_property);
                            db.SaveChanges();
                        }
                        catch (Exception exProp)
                        {
                            m_LogImporter.Error(String.Format("Error inserting defect property for defect {0}: {1}", defect.Id, exProp));
                        }
                    }
                }
                catch (Exception exDefect)
                {
                    m_LogImporter.Error(String.Format("Error inserting defect {0}: {1}", defect.Id, exDefect));
                }
            }

            m_LogImporter.Debug($"Finished inserting defects for object {new_object.Id}.");

            #region end of life extimaiton



            if (Worker.m_enableEoLEstimation)
            {
                try
                {
                    Trend.Trend trend = new Trend.Trend(m_configuration, db);

                    // In the measurements file there are always all components. Consider only components that are measured by the system we are
                    // analysing to estimate EOL

                    System.DateTime transitDateTime = (System.DateTime)db.RssTransitEvents.Where(x => x.Id == IdTransitEvent).Select(x => x.StartingDate).First();


                    System.DateTime? endOfLifeTime = null;
                    double? endOfLifeMileage = null;

                    (endOfLifeTime, endOfLifeMileage) = trend.getObjectEndOfLife(idObject, xComponent.Id, ProcessManager.m_RSystem.Name, transitDateTime);

                    if (endOfLifeTime != null)
                    {
                        var _o = (from o in db.RssObjects where o.Id == idObject select o).First();

                        System.DateTime validEndOfLifeTime = System.DateTime.SpecifyKind(
                            (System.DateTime)endOfLifeTime,
                            DateTimeKind.Unspecified);

                        _o.EndOfLifeTime = validEndOfLifeTime;

                        db.SaveChanges();
                    }

                    if (endOfLifeMileage != null)
                    {
                        var _o = (from o in db.RssObjects where o.Id == idObject select o).First();

                        _o.EndOfLifeSpace = endOfLifeMileage;

                        db.SaveChanges();
                    }
                }
                catch (Exception e)
                {
                    m_LogImporter.Error("Cannot update End off life: " + e.ToString());
                }

            }

            #endregion


            // Add additional data

            int id_parent_table = (from tp in db.RssEfTableParents
                                   where tp.TableName.Equals("rss_measures")
                                   select tp.Id).FirstOrDefault();

            foreach (var addData in xComponent.AdditionalData)
            {
                var filepath = String.Format(@"{0}\{1}", ProcessManager.m_RSystem.Header.TransitSubPath, addData.Value);
                var new_extra_field = new MMTV.RSS.Models.RssObjectAuxDatum
                {
                    IdObject = idObject,
                    InternalField = addData.Name,
                    UserField = addData.Name,
                    TypeField = addData.Type,
                    Value = filepath
                };

                m_LogImporter.Debug($"The path inserted is:{filepath}");
                m_LogImporter.Debug("Insert object with idObject", idObject);
                db.Add(new_extra_field);
                db.SaveChanges();

                if (Worker.m_diagnosticEnabled && addData.Name.Equals("Wheel_Profile"))
                {
                    //count how many points there are in the profile
                    XmlDocument profile = new XmlDocument();
                    String leftOrRight = xComponent.LayoutPosition;
                    int minNumberOfPoints = Int32.Parse(m_configuration["RSS-API:Importer:minNumberOfPointsInProfile"]);
                    int maxNumberOfPoints = Int32.Parse(m_configuration["RSS-API:Importer:maxNumberOfPointsInProfile"]);
                    string transitId = ProcessManager.m_RSystem.Header.TransitID;

                    try
                    {
                        profile.Load(Path.Combine(m_TransitDir, addData.Value));

                        // this variable indicates if the wheel we are considering is left or right considering the train as reference system

                        XmlNode? Points_Num = profile.SelectSingleNode("//Points_Num");

                        if (Points_Num != null)
                        {
                            int numberOfPoints = -1;
                            int.TryParse(Points_Num.InnerText, out numberOfPoints);

                            GravityLevels gravity;

                            if (minNumberOfPoints <= numberOfPoints /*&& numberOfPoints <= maxNumberOfPoints*/) // Is it useful to have an upper bound?  
                            {
                                gravity = GravityLevels.Info;
                            }
                            else
                            {
                                gravity = GravityLevels.Warning;
                            }

                            string msg = $"{numberOfPoints};{minNumberOfPoints};{maxNumberOfPoints};{leftOrRight}";

                            m_diagnostic.EnqueuePresetEvent(m_diagnosticRoot, PresetEventCode.ProfileInfo, transitId, gravity, msg);
                        }
                    }
                    catch (Exception ex)
                    {
                        // for some reason there where some problems with the profile file.
                        // Send a message to the diagnostic with 0 points for this profile

                        string msg = $"0;{minNumberOfPoints};{maxNumberOfPoints};{leftOrRight}";
                        m_diagnostic.EnqueuePresetEvent(m_diagnosticRoot, PresetEventCode.ProfileInfo, transitId, GravityLevels.Error, msg);
                        m_LogImporter.Error($"Error processing profile file: {ex.ToString()}");
                    }
                }
            }


            return new_object;
        }

        public String getDbSize()
        {
            using (MMTV.RSS.Models.RSS_Context db = new MMTV.RSS.Models.RSS_Context(m_DbConnectionString))
            {
                try
                {
                    string? dbName = db.Database.ProviderName;
                    //retrieve DB name
                    DataTable ret = DataTableUtilities.RawSqlQuery(db, $"SELECT pg_size_pretty( pg_database_size('{m_DbName}') )");
                    return ret.Rows[0]["pg_size_pretty"]?.ToString() ?? string.Empty;
                }
                catch (Exception e)
                {
                    m_LogImporter.Error("The DB RSS does not exist or some other problems shows up retrieving the DB size: " + Environment.NewLine +
                        e.Message + Environment.NewLine +
                        (e.InnerException is not null ? e.InnerException.Message : " - no inner - ") +
                        e.StackTrace);
                }
            }
            return string.Empty;
        }
    }
}