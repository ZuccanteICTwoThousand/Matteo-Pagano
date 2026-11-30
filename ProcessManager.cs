/*******************************************************************************************************
 * Author: Massimo Dalla Cia
 * Date: 29 - 07 - 2021
 * Copyright: Mermec Spa
 * Description: Class to handle entire XML
 *******************************************************************************************************/

using NLog;
using RmuImporter.Converters.Xml;
using RmuImporter.Elements.Xml;
using RmuImporter;
using System.Xml;

namespace MMTV.RmuImporterService
{
    public static class ProcessManager
    {
        private static XSystem m_xSystem = null;

        public static XSystem m_RSystem { get { return m_xSystem; } }

        public static XSystem m_RSystemError { get; set; }

        public static XSystem m_RSystemRejected { get; set; }

        private static Logger m_Log = LogManager.GetCurrentClassLogger();
        internal static ForecastXmlEnricher? ForecastXml { get; private set; }

        public static bool LoadXmlSystem(this FileInfo XmlFile)
        {
            bool result = false;
            ForecastXml = null;

            try
            {
                XmlDocument xmlDocument = new XmlDocument();
                xmlDocument.Load(XmlFile.FullName);
                XmlElement? xmlSystem = xmlDocument.GetElementsByTagName("System")[0] as XmlElement;
                if (xmlSystem == null)
                    throw new InvalidOperationException("System element not found in XML file.");

                XmlElement xmlHeader = xmlSystem.ElementByTagName("Header");
                XmlElement xmlCrc32 = xmlSystem.ElementByTagName("Crc32");
                List<XTrain> trains = new List<XTrain>();
                foreach (XmlElement xmlTrain in xmlSystem.GetElementsByTagName("Train"))
                    trains.Add(xmlTrain.ToRTrain());

                if (trains.Count == 0)
                    throw new InvalidOperationException("Train element not found in XML file.");

                m_xSystem = new XSystem()
                {
                    XmlSystemFile = XmlFile.FullName,
                    Name = xmlSystem.Attributes!["Name"]!.Value,
                    Header = xmlHeader.ToRHeader(),
                    Trains = trains,
                    Crc32 = xmlCrc32.ToRCrc32()
                };

                ForecastXml = ForecastXmlEnricher.Prepare(xmlDocument);
                m_xSystem.Header.TransitSubPath = System.IO.Path.Combine(XmlFile.Directory!.Parent!.Name, XmlFile.Directory.Name);

                result = true;
            }
            catch (Exception ex)
            {
                m_Log.Error("Measures.GetToleranceWPMS failed - Exception: " + ex.ToString());
                throw;
            }

            return result;
        }

        public static bool MoveToFolder(this FileInfo XmlFile, string DestinationPath, List<string> OtherFiles = null)
        {
            bool result = true;

            try
            {
                DirectoryInfo diDestination = new DirectoryInfo(System.IO.Path.Combine(DestinationPath, XmlFile.Directory!.Parent!.Parent!.Name, XmlFile.Directory.Parent!.Name)); //, XmlFile.Directory.Name));
                if (!diDestination.Exists)
                    diDestination.Create();

                diDestination = new DirectoryInfo(System.IO.Path.Combine(diDestination.FullName, XmlFile.Directory.Name));
                if (diDestination.Exists)
                    diDestination.Delete(true);

                // Move the transit directory in the destination path (Archive, error, etc)
                bool moved = false;
                int maxRetries = 10;
                while (!moved && maxRetries > 0)
                {
                    moved = true;
                    try
                    {
                        XmlFile.Directory.MoveTo(diDestination.FullName);
                    }
                    catch (Exception ex)
                    {
                        moved = false;
                        Thread.Sleep(1000); // wait a back-off time before do it again
                        m_Log.Warn("Error moving the transit directory in the destination folder: " + ex.ToString());
                    }
                    maxRetries--;
                }

                if (Directory.Exists(XmlFile.Directory.FullName))
                {
                    if (isDirectoryEmpty(XmlFile.Directory.FullName))
                    {
                        Directory.Delete(XmlFile.Directory.FullName);
                    }
                }

                if (Directory.Exists(XmlFile.Directory.Parent.FullName))
                {
                    if (isDirectoryEmpty(XmlFile.Directory.Parent.FullName))
                    {
                        Directory.Delete(XmlFile.Directory.Parent.FullName);
                    }
                }
            }
            catch (Exception ex)
            {
                m_Log.Error(ex.ToString());
                result = false;
            }

            return result;
        }

        private static bool isDirectoryEmpty(string directoryPath)
        {
            string[] files = Directory.GetFiles(directoryPath);
            string[] subdirectories = Directory.GetDirectories(directoryPath);

            // Check if there are any files or subdirectories
            if (files.Length > 0 || subdirectories.Length > 0)
            {
                return false;
            }
            return true;
        }
    }
}