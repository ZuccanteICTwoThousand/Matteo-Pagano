using Microsoft.EntityFrameworkCore;
using MMTV.CommonConfiguration;
using MMTV.RmuImporterService;
using MMTV.RSS.Models;
using Newtonsoft.Json.Linq;
using NLog;
using System.Globalization;
using System.Reflection.Metadata;
using System.Text.Json;


namespace MMTV.RmuImporterService
{
    public class Program
    {

        public static NLog.Logger m_Log;
        public static CommonUserConfig m_commonConf;

        public static async Task Main(string[] args)
        {
            m_Log = LogManager.Setup().LoadConfigurationFromFile("nlog.config").GetCurrentClassLogger();

            // set default culture as en-US
            var cultureInfo = new CultureInfo("en-US");
            var dateformat = new DateTimeFormatInfo();

            dateformat.ShortDatePattern = "dd/MM/yyyy";//learn.microsoft.com/en-us/dotnet/api/system.globalization.datetimeformatinfo?redirectedfrom=MSDN&view=net-7.0
            dateformat.ShortTimePattern = "hh:mm";
            cultureInfo.DateTimeFormat = dateformat;

            CultureInfo.DefaultThreadCurrentCulture = cultureInfo;
            CultureInfo.DefaultThreadCurrentUICulture = cultureInfo;

            IHost host = Host.CreateDefaultBuilder(args)
               .UseWindowsService()
               .ConfigureAppConfiguration((hostingContext, config) =>
               {
                   // Use the project working directory for local development and the application directory for the installed service.
                   var appBaseDir = hostingContext.HostingEnvironment.IsDevelopment() && Environment.UserInteractive
                       ? Directory.GetCurrentDirectory()
                       : AppDomain.CurrentDomain.BaseDirectory;
                   m_Log.Info($"Configuration base path: {appBaseDir}");
                   config.SetBasePath(appBaseDir);

                   // Load the main appsettings.json file (mandatory)
                   // and the environment-specific file (optional, e.g. appsettings.Development.json)
                   config.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
                           .AddJsonFile($"appsettings.{hostingContext.HostingEnvironment.EnvironmentName}.json", optional: true);

                   // Add environment variables to the configuration sources
                   config.AddEnvironmentVariables();

                   // Build a temporary configuration in order to read initial values
                   var tempConfig = config.Build();

                   // Retrieve the database connection string from configuration
                   var connString = tempConfig["Database:RSSConnectionString"];

                   // Initialize common configuration object with base config and connection string
                   m_commonConf = new(tempConfig, connString);

                   if (!string.IsNullOrEmpty(connString))
                   {
                       // Configure DbContext options using PostgreSQL provider
                       var optionsBuilder = new DbContextOptionsBuilder<RSS_Context>();
                       optionsBuilder.UseNpgsql(connString);

                       // Create a temporary DbContext instance to read configuration from DB
                       using var db = new RSS_Context(optionsBuilder.Options);

                       // Retrieve common configuration JSON stored in DB
                       var rows = db.RssUsersConfigs
                           .Where(x =>
                               x.Username == "everybody" &&
                               x.Page == "commonconfig" &&
                               x.Variable == "common")
                           .ToList();

                       if (rows.Count == 0)
                           m_Log.Error("No config rows found in DB for Username='everybody', Page='commonconfig', Variable='common'");

                       var row = rows.Count > 0 ? rows[0] : null;

                       // Merge DB configuration with appsettings configuration
                       // only if a valid JSON configuration is found in the DB
                       if (row != null && !string.IsNullOrWhiteSpace(row.JsonConfig))
                       {
                           // Parse JSON config stored in DB
                           using var doc = JsonDocument.Parse(row.JsonConfig);

                           // Merge DB JSON into existing configuration structure
                           var dict = m_commonConf.JsonMerge(doc.RootElement);

                           // Add merged configuration as an in-memory configuration source
                           config.AddInMemoryCollection(dict);
                       }
                       else
                       {
                           // Log warning if no configuration is found in DB
                           m_Log.Warn("DB has not config");
                       }
                   }
                   else
                   {
                       // Log error if connection string is missing
                       m_Log.Error("DB connection string not found");
                   }
               })
               .ConfigureServices(services =>
               {
                   services.AddHostedService<Worker>();
               })
               .Build();

            m_Log.Info(@"
*********************************************************************************************************
 ____  __  __ _   _   ___                            _              ____                  _          
|  _ \|  \/  | | | | |_ _|_ __ ___  _ __   ___  _ __| |_ ___ _ __  / ___|  ___ _ ____   _(_) ___ ___ 
| |_) | |\/| | | | |  | || '_ ` _ \| '_ \ / _ \| '__| __/ _ \ '__| \___ \ / _ \ '__\ \ / / |/ __/ _ \
|  _ <| |  | | |_| |  | || | | | | | |_) | (_) | |  | ||  __/ |     ___) |  __/ |   \ V /| | (_|  __/
|_| \_\_|  |_|\___/  |___|_| |_| |_| .__/ \___/|_|   \__\___|_|    |____/ \___|_|    \_/ |_|\___\___|

                 _-====-__-======-__-========-_____-============-__
               _(                                                 _)
            OO(           _/_ _  _  _/_   _/_ _  _  _/_           )_
           0  (_          (__(_)(_) (__   (__(_)(_) (__            _)
         o0     (_                                                _)
        o         '=-___-===-_____-========-___________-===-dwb-='
      o                     ______________________________ _____=======_||__
   o      _____           ||                            | |                 |
 .][__n_n_|DD[  ====_____  |                            | |                 |
>(________|__|_[_________]_|____________________________|_|_________________|
_/oo OOOOO oo`  ooo   ooo  'o!o!o                  o!o!o` 'o!o         o!o`
-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-


*********************************************************************************************************
Current Date and Time: " + System.DateTime.Now + @"
Mermec S.p.a.
Badoere di Morgano TV
");

            await host.RunAsync();

            // Ensure all NLog buffers are flushed before exit
            LogManager.Shutdown();
        }
    }
}
