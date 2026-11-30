using NLog;
using RmuImporter;
using static MMTV.MID.Shared.SharedEnums;
using RmuImporter.Utility;
using MMTV.MID.Library;
using System.IO.Compression;
using System.Net;
using System.Diagnostics;
using System.Reflection;
using MMTV.Utilities;
using Newtonsoft.Json.Linq;

namespace MMTV.RmuImporterService
{
    public class Worker : BackgroundService
    {
        private static readonly Logger m_Log = LogManager.GetCurrentClassLogger();
        private const int Custom_delay = 5000;

        private IConfiguration m_configuration;

        private string m_baseFolder;
        private string m_version;

        private string m_inputFilePath;
        private string m_archiveFilePath;
        private string m_errorFilePath;
        private string m_rejectedFilePath;
        private string m_connectionString;
        private int m_timerTickSecond;
        private string m_xmlMeasuresModelName;
        private string m_secondFinalDir;

        private static DirectoryInfo m_currentFilePath;

        private static string m_createPdfReport;
        private static string m_sendEMailWithReportAlarm;
        private static string m_reportFilePath;
        private static string m_reportLanguage = "EN";
        private static double m_zoom = 1.0;
        private static int m_row_height = 400; // in pixels


        // FTP: move to an FTP site results file if it is requested
        private static bool m_ftpEnabled = false;
        private static string m_ftpSite = default(string);
        private static string m_ftpUser = default(string);
        private static string m_ftpPassword = default(string);
        private static string m_ftpBaseDir = default(string);

        //diagnostic
        internal static bool m_diagnosticEnabled = false;

        private static MIDLibrary m_diagnostic = null;
        private int m_timeIntervalSendingStatus; // in seconds
        private DateTime m_lastUpdate = DateTime.Now;
        private string m_diagnosticRoot;
        private string m_midRoot = "";
        private int m_midTimer = 0;

        //email
        private static string m_SMTP_HOST = "";

        // End of Life
        internal static bool m_enableEoLEstimation = false;

        private static int m_PORT = 25;
        private static string m_USER = "";
        private static string m_PSW = "";
        private static bool m_ENABLE_SSL = false;
        private static int m_SMTP_TIMEOUT = 3000;


        private StatusModule m_currentStatus = default;
        private bool enableAsyncTask = false;
        private ProcessDb m_processDb = null;

        private String lastTransitStatus = "";

        public Worker(IConfiguration configuration)
        {
            string envName = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production";
            string settingsImporterService = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, $"appsettings.{envName}.json");
            VerifyAndUpdateConfigImporterService(settingsImporterService);

            enableAsyncTask = Setup(configuration);
            //m_webHostEnvironment = webHostEnvironment;

            AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

            m_processDb = new ProcessDb(m_connectionString, m_configuration);

            if (m_diagnosticEnabled == true)
            {
                DiagnosticConfiguration(configuration);
            }
        }

        private void VerifyAndUpdateConfigImporterService(string filePath)
        {
            var defaultConfig = new Dictionary<string, object>
            {
                { "Logging", new Dictionary<string, object>
                     {
                        { "LogLevel", new Dictionary<string, string>
                            {
                             { "Default", "Information" },
                             { "Microsoft.Hosting.Lifetime", "Information" }
                            }
                        }
                    }
                },
                { "Database",new Dictionary<string, object>
                    {
                        {"CommandTimeout", 60 },
                        {"RSSConnectionString", "Host=localhost;Database=<RSS_DB>;Port=5432;Username=postgres;Password=admin;Command Timeout=600;Include Error Detail=true;" },
                    }
                }
            };

            // check if config file exists. If it exists check if it contains all keys, otherwise add them with their default values
            JObject json;
            if (File.Exists(filePath))
            {
                json = JObject.Parse(File.ReadAllText(filePath));
            }
            else
            {
                json = new JObject();
            }

            // add missing keys with default values in appsettings.json
            UpdateConfig(json, defaultConfig);
            File.WriteAllText(filePath, json.ToString(Newtonsoft.Json.Formatting.Indented));

            // Check if connection strings still contain placeholder values
            var jsonContent = json.ToString();
            if (jsonContent.Contains("<RSS_DB>") || jsonContent.Contains("<MID_DB>"))
            {
                m_Log.Error("appsettings.json contains placeholder values (<RSS_DB> or <MID_DB>). Please update the connection strings in: " + filePath);
                throw new InvalidOperationException("appsettings.json contains placeholder values. Please configure the connection strings in: " + filePath);
            }
        }

        private void UpdateConfig(JObject json, IDictionary<string, object> defaults)
        {
            foreach (var pair in defaults)
            {
                if (json[pair.Key] == null)
                {
                    json[pair.Key] = JToken.FromObject(pair.Value);
                }
                else if (pair.Value is IDictionary<string, object> subDefaults && json[pair.Key] is JObject subJson)
                {
                    UpdateConfig(subJson, subDefaults);
                }
            }
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested && enableAsyncTask)
            {
                m_Log.Debug("Worker running at: {time}", DateTimeOffset.Now);
                CheckNewTransits();
                await Task.Delay(Custom_delay, stoppingToken);
            }
        }

        public bool Setup(IConfiguration configuration)
        {
            HandledError result = default;
            m_Log.Info("Setup => Begin");

            try
            {
                if (configuration != null)
                {
                    m_Log.Info("Setup => File found, start loading settings");
                    m_configuration = configuration;

                    try
                    {
                        // section: ConnectionStrings
                        m_baseFolder = AppDomain.CurrentDomain.BaseDirectory;
                        m_connectionString = configuration["Database:RSSConnectionString"];
                        if (string.IsNullOrEmpty(m_connectionString))
                            m_Log.Error("CRITICAL: Configuration key 'Database:RSSConnectionString' is missing or empty");
                        else
                            m_Log.Debug("Setup => Connection string RSS : " + m_connectionString);


                        // section: Importer
                        m_version = configuration["RSS-API:Importer:VERSION"];

                        m_inputFilePath = configuration["RMU:INPUT_FILE_PATH"];
                        m_archiveFilePath = configuration["RMU:ARCHIVE_FILE_PATH"];
                        m_errorFilePath = configuration["RMU:ERROR_FILE_PATH"];
                        m_rejectedFilePath = configuration["RMU:REJECTED_FILE_PATH"];

                        m_timerTickSecond = 4;
                        m_xmlMeasuresModelName = "_measurements";
                        m_createPdfReport = configuration["RSS-API:Importer:CREATE_PDF_REPORT"];
                        m_sendEMailWithReportAlarm = configuration["RSS-API:Importer:SEND_EMAIL_WITH_REPORT_ALARM"];
                        m_reportLanguage = configuration["RSS-API:PDF:REPORT_LANGUAGE"];

                        // Parse REPORT_ZOOM with null check
                        var reportZoomStr = configuration["RSS-API:PDF:REPORT_ZOOM"];
                        m_zoom = !string.IsNullOrEmpty(reportZoomStr) ? float.Parse(reportZoomStr) : 1.0f;
                        if (string.IsNullOrEmpty(reportZoomStr))
                            m_Log.Warn("Configuration key 'RSS-API:PDF:REPORT_ZOOM' is missing, using default value: 1.0");
                        else
                            m_Log.Debug($"Setup => REPORT_ZOOM = {m_zoom}");

                        // Parse REPORT_ROW_HEIGHT with null check
                        var reportRowHeightStr = configuration["RSS-API:PDF:REPORT_ROW_HEIGHT"];
                        m_row_height = !string.IsNullOrEmpty(reportRowHeightStr) ? int.Parse(reportRowHeightStr) : 20;
                        if (string.IsNullOrEmpty(reportRowHeightStr))
                            m_Log.Warn("Configuration key 'RSS-API:PDF:REPORT_ROW_HEIGHT' is missing, using default value: 20");
                        else
                            m_Log.Debug($"Setup => REPORT_ROW_HEIGHT = {m_row_height}");




                        // Mail parameters
                        m_SMTP_HOST = configuration["Mail:SMTP_HOST"];
                        var portStr = configuration["Mail:PORT"];
                        m_PORT = !string.IsNullOrEmpty(portStr) ? Int32.Parse(portStr) : 587;
                        if (string.IsNullOrEmpty(portStr))
                            m_Log.Warn("Configuration key 'Mail:PORT' is missing, using default value: 587");
                        else
                            m_Log.Debug($"Setup => SMTP PORT = {m_PORT}");
                        m_USER = configuration["Mail:USER"];
                        m_PSW = configuration["Mail:PSW"];


                        // section: FTP
                        var ftpEnabledStr = configuration["RSS-API:FTP:enabled"];
                        m_ftpEnabled = !string.IsNullOrEmpty(ftpEnabledStr) ? bool.Parse(ftpEnabledStr) : false;
                        if (string.IsNullOrEmpty(ftpEnabledStr))
                            m_Log.Warn("Configuration key 'RSS-API:FTP:enabled' is missing, using default value: false");
                        else
                            m_Log.Debug($"Setup => FTP Enabled = {m_ftpEnabled}");
                        m_ftpSite = configuration["RSS-API:FTP:ftpSite"];
                        m_ftpUser = configuration["RSS-API:FTP:ftpUser"];
                        m_ftpPassword = configuration["RSS-API:FTP:ftpPassword"];
                        m_ftpBaseDir = configuration["RSS-API:FTP:baseDir"];

                        // section: End of Life
                        var eolEnabledStr = configuration["RSS-API:EOL:enabled"];
                        m_enableEoLEstimation = !string.IsNullOrEmpty(eolEnabledStr) ? bool.Parse(eolEnabledStr) : false;
                        if (string.IsNullOrEmpty(eolEnabledStr))
                            m_Log.Warn("Configuration key 'RSS-API:EOL:enabled' is missing, using default value: false");
                        else
                            m_Log.Debug($"Setup => EOL Estimation Enabled = {m_enableEoLEstimation}");

                        // section: Diagnostic
                        var diagnosticEnabledStr = configuration["RSS-API:Diagnostic:Enabled"];
                        m_diagnosticEnabled = !string.IsNullOrEmpty(diagnosticEnabledStr) ? bool.Parse(diagnosticEnabledStr) : false;
                        if (string.IsNullOrEmpty(diagnosticEnabledStr))
                            m_Log.Warn("Configuration key 'RSS-API:Diagnostic:Enabled' is missing, using default value: false");
                        else
                            m_Log.Debug($"Setup => Diagnostic Enabled = {m_diagnosticEnabled}");
                        var expiredDefaultStr = configuration["RSS-API:Diagnostic:ExpiredDefault"];
                        m_timeIntervalSendingStatus = !string.IsNullOrEmpty(expiredDefaultStr) ? int.Parse(expiredDefaultStr) : 3600;
                        if (string.IsNullOrEmpty(expiredDefaultStr))
                            m_Log.Warn("Configuration key 'RSS-API:Diagnostic:ExpiredDefault' is missing, using default value: 3600");
                        else
                            m_Log.Debug($"Setup => Time Interval Sending Status = {m_timeIntervalSendingStatus}");
                        m_midRoot = configuration["RSS-API:Diagnostic:Root"];
                        var statusTimerStr = configuration["RSS-API:Diagnostic:StatusTimer"];
                        m_midTimer = !string.IsNullOrEmpty(statusTimerStr) ? Convert.ToInt32(statusTimerStr) : 300;
                        if (string.IsNullOrEmpty(statusTimerStr))
                            m_Log.Warn("Configuration key 'RSS-API:Diagnostic:StatusTimer' is missing, using default value: 300");
                        else
                            m_Log.Debug($"Setup => MID Timer = {m_midTimer}");
                    }
                    catch (Exception ex)
                    {
                        result = HandledError.ConfigGenericError;
                        m_Log.Error(ex.ToString());
                    }

                    if (result != HandledError.OK)
                        m_currentStatus = StatusModule.ErrorConfiguration;
                    else
                    {
                        m_Log.Info("Configuration file uploaded correctly");
                        return true;
                    }
                }
                else
                {
                    m_Log.Error("Configuration file not found or invalid");
                    result = HandledError.ConfigGenericError;
                    m_currentStatus = StatusModule.ErrorConfiguration;
                }
            }
            catch (Exception exLFF)
            {
                result = HandledError.ConfigGenericError;
                m_Log.Error(exLFF.Message);
            }

            m_Log.Info("Setup => End > Result : " + result);
            return false;
        }

        private void DiagnosticConfiguration(IConfiguration configuration)
        {
            m_diagnostic = new MIDLibrary(m_midRoot, FileVersionInfo.GetVersionInfo(Assembly.GetExecutingAssembly().Location).FileVersion);
            string midConfig = Path.Combine(m_baseFolder, "Config", "Diagnostics.xml");

            if (!File.Exists(midConfig))
            {
                m_Log.Error($"Mid config file {midConfig} does not exists");
            }


            var res = m_diagnostic.Configure(midConfig);
            bool diagnosticReady = false;
            if (res.Success())
            {
                m_Log.Info("MID Configured");

                var res2 = m_diagnostic.Activate(m_midTimer); // set refresh period of status to mid collector
                if (res2.Success())
                {
                    m_Log.Info("MID Activated");
                    LoadDiagnostic(m_diagnostic, m_midRoot);
                    diagnosticReady = true;
                }
            }

            if (!diagnosticReady)
            {
                m_diagnosticEnabled = false;
                m_Log.Error("Diagnostic disabled because MID configuration or activation failed");
            }

            HandledError result = default;
            m_Log.Info("Start => Begin");

            if (Directory.Exists(m_inputFilePath))
            {
                if (Directory.Exists(m_rejectedFilePath))
                {
                    if (Directory.Exists(m_archiveFilePath))
                    {

                        if (!m_processDb.LoadingRssTables())
                        {
                            result = HandledError.GenericError;
                            m_Log.Error("Generic error");
                        }
                    }
                    else
                    {
                        result = HandledError.ArchivePathNotFound;
                        m_Log.Error("Start => Archive path not found");
                    }
                }
                else
                {
                    result = HandledError.RejectedPathNotFound;
                    m_Log.Error("Start => Reject path not found");
                }
            }
            else
            {
                result = HandledError.InputPathNotFound;
                m_Log.Error("Start => Input path not found");
            }

            m_Log.Info("Start => End > Result : " + result);
        }


        /// <summary>
        /// This method watch periodically if there are new transit folders that could be imported
        /// </summary>
        private void CheckNewTransits()
        {
            try
            {
                foreach (var currSitePath in Directory.GetDirectories(m_inputFilePath))              // site name (i.e. S.Lorenzo)
                {
                    if (m_diagnosticEnabled)
                    {
                        m_diagnostic.FillPublicStatus(m_diagnosticRoot, "IMPORTER_STATUS", "Idle", GravityLevels.Info, m_timeIntervalSendingStatus);
                        m_diagnostic.FillPublicStatus(m_diagnosticRoot, "Last_transit_imported", lastTransitStatus, GravityLevels.Info, m_timeIntervalSendingStatus);
                        String dbSize = m_processDb.getDbSize();
                        m_diagnostic.FillPublicStatus(m_diagnosticRoot, "DB_RSS_size", dbSize, GravityLevels.Info, m_timeIntervalSendingStatus);
                    }

                    DirectoryInfo transits = new DirectoryInfo(currSitePath);
                    foreach (var currTransitPath in transits.GetDirectories())          // TransitId
                    {

                        DirectoryInfo systems = new DirectoryInfo(currTransitPath.FullName);
                        foreach (var currSystemPath in systems.GetDirectories())    // System folder
                        {
                            if (m_diagnosticEnabled)
                            {
                                m_diagnostic.FillPublicStatus(m_diagnosticRoot, "IMPORTER_STATUS", "Importing new transit", GravityLevels.Info, m_timeIntervalSendingStatus);
                                m_Log.Info("*********** mid status filled with info for importing");
                            }

                            var xmlFiles = currSystemPath.GetFiles(String.Format("*{0}.xml", m_xmlMeasuresModelName));
                            m_currentFilePath = currSystemPath;

                            m_Log.Debug("Tick event => Get files list, count : " + xmlFiles.Length);

                            foreach (var xmlFile in xmlFiles)
                            {
                                m_Log.Info("Tick event => Current file : " + xmlFile.FullName);

                                var xmlSystemAndVersion = xmlFile.SystemNameAndVersion();
                                var allowedVersions = Versions;
                                if (allowedVersions.Contains(xmlSystemAndVersion))
                                {
                                    m_Log.Debug("Tick event => Version OK");

                                    m_Log.Info("Loading RSS table to have the last thresholds saved in the DB");
                                    m_processDb.LoadingRssTables();

                                    if (xmlFile.LoadXmlSystem())
                                    {
                                        m_Log.Debug("Tick event => Data loaded in memory, start process");

                                        if (m_processDb.Elaborate(Path.GetDirectoryName(xmlFile.FullName)))
                                        {
                                            m_Log.Info("Tick event => Process OK, transit is moved to archive path");

                                            if (m_diagnosticEnabled)
                                            {
                                                lastTransitStatus = "Last_transit_imported";
                                                m_diagnostic.FillPublicStatus(m_diagnosticRoot, lastTransitStatus, "Transit accepted", GravityLevels.Info, m_timeIntervalSendingStatus);
                                                m_Log.Info("*********** mid status filled with info for last transit accepted");
                                            }

                                            xmlFile.MoveToFolder(m_archiveFilePath);

                                            
                                            // move to FTP destination folder if it is enabled
                                            if (m_ftpEnabled)
                                            {
                                                string transitDir = new DirectoryInfo(Path.Combine(m_archiveFilePath, currSitePath, currTransitPath.Name, currSystemPath.Name)).FullName;
                                                m_Log.Info($"Try to move to the FTP site the following transit: {transitDir}");

                                                if (moveToFTP(transitDir))
                                                {
                                                    m_Log.Info($"Transit {currSystemPath.FullName} successfully transferred via FTP");
                                                }
                                                else
                                                {
                                                    m_Log.Error($"Some errors occur during the FTP transfer of transit {currSystemPath.FullName}");
                                                }
                                            }

                                        }
                                        else
                                        {

                                            if (m_diagnosticEnabled)
                                            {
                                                lastTransitStatus = "Last_transit_imported";
                                                m_diagnostic.FillPublicStatus(m_diagnosticRoot, lastTransitStatus, "Transit invalid", GravityLevels.Info, m_timeIntervalSendingStatus);
                                                m_Log.Info("*********** mid status filled with info for last transit invalid");
                                            }
                                            ProcessManager.m_RSystemError = ProcessManager.m_RSystem;
                                            m_Log.Error("Tick event => Process ko, transit is moved to error path");
                                            xmlFile.MoveToFolder(m_errorFilePath);
                                        }
                                    }
                                }
                                else
                                {
                                    ProcessManager.m_RSystemRejected = ProcessManager.m_RSystem;

                                    if (m_diagnosticEnabled)
                                    {
                                        lastTransitStatus = "Last_transit_imported";
                                        m_diagnostic.FillPublicStatus(m_diagnosticRoot, lastTransitStatus, "Transit with a wrong system type or version", GravityLevels.Info, m_timeIntervalSendingStatus);
                                        m_Log.Info("*********** mid status filled with info for last transit wrong");
                                    }

                                    m_Log.Error(
                                        "Tick event => Process KO, XML system/version '{XmlSystemVersion}' is not in allowed versions [{AllowedVersions}]; file is moved to reject path",
                                        xmlSystemAndVersion,
                                        string.Join(", ", allowedVersions));
                                    xmlFile.MoveToFolder(m_rejectedFilePath);
                                }
                            }

                            if (m_diagnosticEnabled)
                            {
                                m_diagnostic.FillPublicStatus(m_diagnosticRoot, "IMPORTER_STATUS", "Importing ended", GravityLevels.Info, m_timeIntervalSendingStatus);
                            }
                        }
                    }

                    if ((DateTime.Now - m_lastUpdate).TotalSeconds > m_timeIntervalSendingStatus && m_diagnosticEnabled)
                    {
                        m_lastUpdate = DateTime.Now;
                        m_diagnostic.EnqueueStatus();
                        m_Log.Info("*********** mid status enqueued");
                    }
                }
            }
            catch (Exception e)
            {
                m_Log.Error(e.Message);
            }
        }


        /// <summary>
        /// This method load the diagnostic in the Importer. It is called by the MPDC server (see Start() method)
        /// </summary>
        /// <param name="diagnostic"></param>
        /// <returns></returns>
        public HandledError LoadDiagnostic(object diagnostic, string root)
        {
            m_diagnosticEnabled = true;
            m_diagnostic = (MIDLibrary)diagnostic;
            m_diagnosticRoot = root;

            HandledError result = default;
            m_Log.Info("Loading Diagnositc in the importer service");

            try
            {
                m_processDb.LoadDiagnostic(m_diagnostic, m_diagnosticRoot);
            }
            catch (Exception ex)
            {
                result = HandledError.GenericError;
                m_Log.Error("LoadDiagnostic => Generic error : " + ex.ToString() + (ex.InnerException != null ? " - Other : " + ex.InnerException.Message : ""));
            }

            m_Log.Info("LoadDiagnostic => End > Result : " + result);
            return result;
        }


        /// <summary>
        /// Move a transit directory and its folder to a FTP server. 
        /// In this method is transfered a zip file containing information produce by a system for a specific transit. 
        /// </summary>
        /// <param name="srcDir"></param>
        /// <returns></returns>
        private bool moveToFTP(string srcDir)
        {
            bool ret = false;
            string logPrefix = "ImportProcess.moveToFTP: ";
            try
            {

                string system = Path.GetFileName(srcDir);
                string transitId = Path.GetFileName(Directory.GetParent(srcDir)!.FullName);
                string zipFile = transitId + "_" + system + ".zip";

                m_Log.Info($"{logPrefix} try to send the following zip {zipFile}");

                // MDC evaluate to apply a style-sheet to measurements file

                using (Stream memoryStream = new MemoryStream())
                {
                    using (var archive = new ZipArchive(memoryStream, ZipArchiveMode.Create, true))
                    {
                        foreach (string path in Directory.EnumerateFiles(srcDir))
                        {
                            ZipArchiveEntry entry = archive.CreateEntry(Path.GetFileName(path));

                            using (Stream entryStream = entry.Open())
                            using (Stream fileStream = File.OpenRead(path))
                            {
                                fileStream.CopyTo(entryStream);
                            }
                        }
                    }

                    memoryStream.Seek(0, SeekOrigin.Begin);

                    string uri = "ftp://" + m_ftpSite + "/" + m_ftpBaseDir + "/" + zipFile;
                    var request = WebRequest.Create(uri);
                    request.Credentials = new NetworkCredential(m_ftpUser, m_ftpPassword);
                    request.Method = WebRequestMethods.Ftp.UploadFile;
                    using (Stream ftpStream = request.GetRequestStream())
                    {
                        memoryStream.CopyTo(ftpStream);
                    }
                }
                m_Log.Info($"{logPrefix} transfer completed");
                ret = true;
            }
            catch (Exception ex)
            {
                m_Log.Error("Error in moveToFTP method. " + ex.ToString());
                ret = false;
            }
            return ret;
        }

        public List<string> Versions { get { return m_version.Split('|').ToList(); } }
    }
}
