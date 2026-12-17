using hstCMM.Common;
using hstCMM.Load_Order_Editor;
using hstCMM.Shared;
using Microsoft.VisualBasic;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;
using Microsoft.WindowsAPICodePack.Shell;
using Microsoft.WindowsAPICodePack.Taskbar;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using SevenZipExtractor;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using File = System.IO.File;

namespace hstCMM
{
    public partial class frmLoadOrder : Form
    {
        public const byte Steam = 0, MS = 1, Custom = 2, SFSE = 3;
        private const int dropDownWidth = 200;
        public static ActivityLog activityLog;
        public static string GamePath, GameName;
        public static bool NoWarn, log;
        public static int returnStatus, currentIndex;
        public int Game = Properties.Settings.Default.Game;
        private readonly Tools tools = new();
        private CancellationTokenSource cancellationTokenSource;
        private System.Drawing.Rectangle dragBoxFromMouseDown;
        private Tools.Configuration Groups = new();
        private string LastProfile, tempstr;
        private List<string> pluginList;
        private int previousRowIndex, newRowIndex;

        private bool Profiles = false, GridSorted = false, AutoUpdate = false, ActiveOnly = false,
            AutoSort = false, isModified = false, LooseFiles, GameExists, devMode = false;

        private int rowIndexFromMouseDown, rowIndexOfItemUnderMouseToDrop, GameVersion = Steam;
        private static readonly string[] PluginExtensions = { ".esp", ".esm", ".esl" };

        private static bool IsExcludedPlugin(string name) =>
            name.Contains("blueprintships-", StringComparison.OrdinalIgnoreCase);

        public frmLoadOrder(string parameter)
        {
            InitializeComponent();

            this.KeyPreview = true; // Ensure the form captures key presses
            this.KeyUp += new System.Windows.Forms.KeyEventHandler(KeyEvent); // Handle <enter> for search

            InitLogging(); // Logging

            foreach (var arg in Environment.GetCommandLineArgs()) // Handle some command line arguments
            {
                if (arg.Equals("-noauto", StringComparison.InvariantCultureIgnoreCase))
                {
                    ChangeSettings(false); // Disable auto settings
                    NoWarn = false;
                    Properties.Settings.Default.NoWarn = false;
                    SaveSettings();
                    sbar3("Auto Settings Disabled");
                    activityLog.WriteLog("Auto Settings Disabled via command line");
                }

                if (arg.Equals("-reset", StringComparison.InvariantCultureIgnoreCase))
                {
                    ResetPreferences();
                    System.Windows.Forms.Application.Exit();
                }

                if (arg.Equals("-norestore", StringComparison.InvariantCultureIgnoreCase))
                {
                    Properties.Settings.Default.AutoRestore = false;
                    SaveSettings();
                    sbar3("Auto Restore Disabled");
                    activityLog.WriteLog("Auto Restore Disabled via command line");
                }
            }

            SetupGame();

            // Check catalog
            frmCatalogFixer catalogFixer = new();
            if (Properties.Settings.Default.AutoCheck && GameExists)
            {
                tempstr = catalogFixer.CatalogStatus;
                if (tempstr != null && catalogFixer.CatalogStatus.Contains("Error", StringComparison.OrdinalIgnoreCase))
                    catalogFixer.Show(); // Show catalog fixer if catalog broken
                if (!Properties.Settings.Default.AutoRestore)
                    activityLog.WriteLog("Catalog autorestore is off");
            }

            LooseFilesCheck(); // Check if loose files are enabled
            DetectApps(); // Detect other apps
            SetTheme(); // Light/Dark mode

            // Create BlockedMods.txt if necessary
            try
            {
                if (!Directory.Exists(Tools.LocalAppDataPath))
                    Directory.CreateDirectory(Tools.LocalAppDataPath);
                if (!File.Exists(System.IO.Path.Combine(Tools.LocalAppDataPath, "BlockedMods.txt")))
                    File.Create(System.IO.Path.Combine(Tools.LocalAppDataPath, "BlockedMods.txt")).Close();
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show(ex.Message);
            }

            // UI Setup
            SetUpMenus();
            SetupColumns();

            // Do a 1-time backup of [GameNmae]Custom.ini if it doesn't exist
            BackupCustomINI();

            if (Properties.Settings.Default.LOOTEnabled) // Cache LOOT groups
                ReadLOOTGroups();

            pluginList = tools.GetPluginList(Game, false); // Cache plugins <-- Check this in case of problems

            // Initialise profiles
            if (Properties.Settings.Default.ProfileOn)
            {
                toolStripMenuProfilesOn.Checked = true;
                Profiles = true;
                chkProfile.Checked = true;
            }
            else
                Profiles = false;

            LastProfile ??= Properties.Settings.Default.LastProfile;

            foreach (var arg in Environment.GetCommandLineArgs()) // Handle other command line arguments
            {
                if (arg.StartsWith("-profile", StringComparison.InvariantCultureIgnoreCase))
                {
                    tempstr = System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName, Environment.GetCommandLineArgs()[2]);
                    //LastProfile = Environment.GetCommandLineArgs()[2];
                    SwitchProfile(tempstr);
                }
                if (arg.Equals("-dev"))
                {
                    testToolStripMenuItem.Visible = true;
                    gameSelectToolStripMenuItem.Visible = true;
                    devMode = true;
                }
            }

            cmbProfile.Enabled = Profiles;
            if (Profiles)
            {
                tempstr = System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName);
                if (!Directory.Exists(tempstr))
                    Directory.CreateDirectory(tempstr);
                GetProfiles();
            }
            else
                InitDataGrid();

            foreach (var arg in Environment.GetCommandLineArgs()) // Handle run command line argument
            {
                if (arg.Equals("-run", StringComparison.InvariantCultureIgnoreCase))
                {
                    RunGame();
                    this.WindowState = FormWindowState.Minimized;
                    System.Windows.Forms.Application.Exit();
                }

                if (arg.Equals("-runsfse", StringComparison.InvariantCultureIgnoreCase))
                {
                    if (SFSEswitch())
                        RunGame();
                    this.WindowState = FormWindowState.Minimized;
                    System.Windows.Forms.Application.Exit();
                }
            }

            // Creations update
            bool BackupStatus = false;
            if (Properties.Settings.Default.CreationsUpdate)
            {
                Properties.Settings.Default.CreationsUpdate = false;
                SaveSettings();
                BackupStatus = catalogFixer.BackupCatalog();
                tempstr = BackupStatus ? "Catalog backed up" : "Catalog backup is up to date";
                Properties.Settings.Default.AutoRestore = true;
                creationsUpdateToolStripMenuItem.Checked = false;
                MessageBox.Show(tempstr + "\nAuto Restore turned on\n\nYou can now play the game normally until the next time you want to update\n\n" +
                    "Remember to choose the Prepare for Creations Update option again before you update or add new mods", "Creations update complete");
                activityLog.WriteLog("Creations update complete, backup status: " + BackupStatus);
            }

            // Apply bold styling when ActiveOnly is enabled
            btnActiveOnly.Font = new System.Drawing.Font(btnActiveOnly.Font, ActiveOnly ? FontStyle.Bold : FontStyle.Regular);

            // Reset defaults if AutoReset is enabled
            if (Properties.Settings.Default.AutoReset)
                ResetDefaults();

            // Handle AutoUpdate logic
            if (AutoUpdate)
            {
                int changes = SyncPlugins();
                if (changes > 0)
                {
                    sbar4($"Changes: {changes}");
                    if (AutoSort)
                        RunLOOT(true);

                    //InitDataGrid();
                }
            }

            foreach (var arg in Environment.GetCommandLineArgs()) // Handle command line argument
            {
                if (arg.Equals("-installmod", StringComparison.InvariantCultureIgnoreCase))
                {
                    InstallMod();
                }
            }

            this.Text = tools.AppName() + " - " + GameName + " "; // Show selected game in title bar
            txtSearchBox?.Text = Properties.Settings.Default.SearchText;
            currentIndex = Properties.Settings.Default.LastRow;
            GetPreviousIndex();
            ResizeProfileCombobox();
        }

        private void BackupCustomINI()
        {
            tempstr = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                System.IO.Path.Combine("My Games", GameName, GameName + "Custom.ini"));
            if (!File.Exists(tempstr + ".bak") && File.Exists(tempstr))
            {
                sbar2($"{GameName}Custom.ini backed up to {GameName}Custom.ini.bak");
                File.Copy(tempstr, tempstr + ".bak");
            }
        }

        private void LooseFilesCheck()
        {
            string LooseFilesDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", GameName),
             filePath = System.IO.Path.Combine(LooseFilesDir, GameName + "Custom.ini");
            try
            {
                if (File.Exists(filePath))
                {
                    var CustomINI = File.ReadAllLines(filePath);
                    foreach (var lines in CustomINI)
                        if (lines.Contains("bInvalidateOlderFiles"))
                        {
                            Properties.Settings.Default.LooseFiles = true;
                            LooseFiles = true;
                            break;
                        }
                }
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
            }
        }

        private void InitLogging()
        {
            activityLog = new ActivityLog();
            activityLog.LogRichTextBox = rtbLog; // reference the RichTextBox in TableLayoutPanel
            if (Properties.Settings.Default.Log)
            {
                tempstr = Properties.Settings.Default.LogFileDirectory;
                if (tempstr == "")
                    tempstr = Tools.LocalAppDataPath;
                log = true;
                activityLog.LoadLog(System.IO.Path.Combine(tempstr, "Activity Log.txt"));
                btnLog.Font = new System.Drawing.Font(btnLog.Font, log ? FontStyle.Bold : FontStyle.Regular);
                SetupLogRow();
            }
        }

        public static void SetupJumpList()
        {
            if (!TaskbarManager.IsPlatformSupported)
                return;

            try
            {
                JumpList jumpList = JumpList.CreateJumpList();
                jumpList.KnownCategoryToDisplay = JumpListKnownCategoryType.Recent;

                // Add custom tasks with command-line argument
                JumpListLink runGameTask = new JumpListLink(System.Windows.Forms.Application.ExecutablePath, "Run Game")
                {
                    Arguments = "-run",
                    IconReference = new IconReference(System.Windows.Forms.Application.ExecutablePath, 0),
                    WorkingDirectory = System.IO.Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath),
                    Title = "Run Game"
                };

                JumpListLink runGameSFSETask = new JumpListLink(System.Windows.Forms.Application.ExecutablePath, "Run Game - SFSE")
                {
                    Arguments = "-runsfse",
                    IconReference = new IconReference(System.Windows.Forms.Application.ExecutablePath, 0),
                    WorkingDirectory = System.IO.Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath),
                    Title = "Run Game - SFSE"
                };

                JumpListLink devModeTask = new JumpListLink(System.Windows.Forms.Application.ExecutablePath, "Dev Mode")
                {
                    Arguments = "-dev",
                    IconReference = new IconReference(System.Windows.Forms.Application.ExecutablePath, 0),
                    WorkingDirectory = System.IO.Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath),
                    Title = "Dev Mode"
                };

                JumpListLink disableSettings = new JumpListLink(System.Windows.Forms.Application.ExecutablePath, "Disable Settings")
                {
                    Arguments = "-noauto",
                    IconReference = new IconReference(System.Windows.Forms.Application.ExecutablePath, 0),
                    WorkingDirectory = System.IO.Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath),
                    Title = "Disable Settings"
                };

                JumpListLink disableCatalogRestore = new JumpListLink(System.Windows.Forms.Application.ExecutablePath, "Disable Catalog Restore")
                {
                    Arguments = "-norestore",
                    IconReference = new IconReference(System.Windows.Forms.Application.ExecutablePath, 0),
                    WorkingDirectory = System.IO.Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath),
                    Title = "Disable Catalog Restore"
                };

                JumpListLink installMod = new JumpListLink(System.Windows.Forms.Application.ExecutablePath, "Install Mod")
                {
                    Arguments = "-installmod",
                    IconReference = new IconReference(System.Windows.Forms.Application.ExecutablePath, 0),
                    WorkingDirectory = System.IO.Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath),
                    Title = "Install Mod"
                };

                /*JumpListLink DemoTask = new JumpListLink(Application.ExecutablePath, "Demo Profile")
                {
                    Arguments = "-profile Demo.txt",
                    IconReference = new IconReference(Application.ExecutablePath, 0),
                    WorkingDirectory = Path.GetDirectoryName(Application.ExecutablePath),
                    Title = "Demo Profile"
                };*/

                jumpList.AddUserTasks(runGameTask, runGameSFSETask, devModeTask, disableSettings, disableCatalogRestore, installMod);
                jumpList.Refresh();
            }
            catch (Exception ex)
            {
                activityLog.WriteLog("Jump List setup failed: " + ex.Message);
            }
        }

        public void LogError(string message)
        {
            activityLog.WriteLog("ERROR: " + message);
            sbar(message);
        }

        public void ResetPreferences() // Reset user preferences
        {
            string localAppDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string appPreferencesPath = System.IO.Path.Combine(localAppDataPath, "hstCMM");

            if (Tools.ConfirmAction("Are you sure you want to reset user preferences?", "This will delete all user settings and preferences",
                MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation, true) == DialogResult.No) // Override Nowarn
                return;

            if (Directory.Exists(appPreferencesPath))
            {
                Directory.Delete(appPreferencesPath, true); // true to delete subdirectories and files
                activityLog.WriteLog("User preferences reset successfully.");
                tools.RestartApp("User preferences reset successfully.");
            }
            else
            {
                MessageBox.Show("No preferences found to reset.");
            }
        }

        private int CheckAndDeleteINI(string FileName)
        {
            string FolderPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", Tools.GameName);
            tempstr = System.IO.Path.Combine(FolderPath, FileName);
            if (File.Exists(tempstr))
            {
                tools.DeleteFileToBin(tempstr);
                return 1;
            }
            else
                return 0;
        }

        private static bool CheckGameCustom()
        {
            return Tools.FileCompare(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                     "My Games", GameName, $"{GameName}Custom.ini"), System.IO.Path.Combine(Tools.CommonFolder, $"{GameName}Custom.ini"));
        }

        private void CreateZipFromFiles(List<string> files, string zipPath)
        {
            using (FileStream zipToOpen = new FileStream(zipPath, FileMode.Create))
            {
                using (ZipArchive archive = new ZipArchive(zipToOpen, ZipArchiveMode.Create))
                {
                    foreach (string file in files)
                    {
                        ZipArchiveEntry entry = archive.CreateEntryFromFile(file, System.IO.Path.GetFileName(file), CompressionLevel.Fastest);
                    }
                }
            }
        }

        private static int DeleteLooseFileFolders()
        {
            frmDeleteLooseFiles fdl = new frmDeleteLooseFiles();

            try
            {
                fdl.ShowDialog();
            }
            catch { }

            return returnStatus;
        }

        private static bool GameSwitchWarning()
        {
            return (Tools.ConfirmAction("Do you want to proceed?\nAn app restart may be required to enable certain features.",
                "Switching to a no mods profile is suggested before proceeding",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, true) == DialogResult.Yes);
        }

        private static void SaveSettings()
        {
            Properties.Settings.Default.Save();
        }

        private static void SetColumnVisibility(bool condition, ToolStripMenuItem menuItem, DataGridViewColumn column)
        {
            menuItem.Checked = condition;
            column.Visible = condition;
        }

        private void aboutToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.ShowAbout();
        }

        private void activateNewModsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            activateNewModsToolStripMenuItem.Checked = !activateNewModsToolStripMenuItem.Checked;
            Properties.Settings.Default.ActivateNew = activateNewModsToolStripMenuItem.Checked;
        }

        private void ActiveOnlyToggle()
        {
            ActiveOnly = !activeOnlyToolStripMenuItem.Checked;
            activeOnlyToolStripMenuItem.Checked = ActiveOnly;
            Properties.Settings.Default.ActiveOnly = ActiveOnly;
            bool isEnabled;

            if (ActiveOnly && dataGridView1.Rows.Count > 1000)
            {
                sbar("Too many rows to filter");
                ActiveOnly = Properties.Settings.Default.ActiveOnly = activeOnlyToolStripMenuItem.Checked = false;
                return;
            }

            sbar4("Loading...");
            statusStrip1.Refresh();

            bool showAll = !ActiveOnly;
            dataGridView1.SuspendLayout();
            foreach (DataGridViewRow row in dataGridView1.Rows)
            {
                isEnabled = row.Cells["ModEnabled"].Value as bool? ?? false;
                row.Visible = showAll || isEnabled;
            }

            dataGridView1.ResumeLayout();
            sbar4(showAll ? "All mods shown" : "Active mods only");
            btnActiveOnly.Font = new System.Drawing.Font(btnActiveOnly.Font, ActiveOnly ? FontStyle.Bold : FontStyle.Regular);
            ResizeForm();
            if (dataGridView1.CurrentRow != null) // Keep the current row in view after turning filter off
                dataGridView1.FirstDisplayedScrollingRowIndex = dataGridView1.CurrentRow.Index;
        }

        private void activeOnlyToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ActiveOnlyToggle();
        }

        private int AddMissing()
        {
            int addedFiles = 0;
            if (!CheckGamePath() || string.IsNullOrEmpty(GamePath))
                return 0;

            string directory = System.IO.Path.Combine(GamePath, "Data");
            List<string> pluginFiles = tools.GetPluginList(Game); // Add .esm files

            try
            {
                pluginFiles.AddRange(Directory.EnumerateFiles(directory, "*.esp", System.IO.SearchOption.TopDirectoryOnly) // Add .esp files
                                              .Select(System.IO.Path.GetFileName));
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show($"Error reading plugin files: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 0;
            }

            var existingPlugins = new HashSet<string>(
                dataGridView1.Rows.Cast<DataGridViewRow>()
                                 .Select(row => row.Cells["PluginName"].Value?.ToString())
                                 .Where(value => !string.IsNullOrEmpty(value))
            );

            var filesToAdd = pluginFiles.Except(existingPlugins)
                                        .Except(tools.BethFiles)
                                        .ToList();

            foreach (var file in filesToAdd)
            {
                int rowIndex = dataGridView1.Rows.Add();
                var row = dataGridView1.Rows[rowIndex];

                row.Cells["ModEnabled"].Value = file.Contains(".esm") && Properties.Settings.Default.ActivateNew; // Activate if preference set
                row.Cells["PluginName"].Value = file;

                addedFiles++;
                activityLog.WriteLog($"Adding {file} to Plugins.txt");
            }

            if (addedFiles > 0)
            {
                isModified = true;
                SavePlugins(); // Save changes to Plugins.txt
            }

            sbar4($"Plugins added: {addedFiles}");
            activityLog.WriteLog($"Plugins added: {addedFiles}");
            return addedFiles;
        }

        private void allTheThingsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            BackupPlugins();
            BackupBlockedMods(true); // Use Documents folder
            BackupContentCatalog(true);
            BackupLOOTUserlist(true);
            BackupProfiles();
            BackupAppSettings(true);
        }

        private void appAppDataToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.OpenDirectory(Tools.LocalAppDataPath);
        }

        private void ApplySettings(Dictionary<string, object?> imported)
        {
            foreach (var kvp in imported)
            {
                var key = kvp.Key;
                if (Properties.Settings.Default.Properties[key] is null) continue;

                try
                {
                    var targetProp = Properties.Settings.Default.Properties[key];
                    var targetType = targetProp.PropertyType;

                    if (kvp.Value is null)
                    {
                        Properties.Settings.Default[key] = null;
                        continue;
                    }

                    // System.Text.Json deserializes numbers as JsonElement by default when object; handle common cases
                    if (kvp.Value is System.Text.Json.JsonElement je)
                    {
                        object? converted = JsonElementToType(je, targetType);
                        Properties.Settings.Default[key] = converted;
                    }
                    else
                    {
                        // Try direct convert (covers strings, bools, etc.)
                        var converted = Convert.ChangeType(kvp.Value, targetType);
                        Properties.Settings.Default[key] = converted;
                    }
                }
                catch
                {
                    LogError($"Failed to import setting: {key}");
                    // Ignore single-property failures and continue
                }
            }
        }

        private void appSettingsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            BackupAppSettings();
        }

        private void appSettingsToolStripMenuItem1_Click(object sender, EventArgs e)
        {
            RestoreAppSettings();
        }

        private void archiveModToolStripMenuItem_Click_1(object sender, EventArgs e) // Make a zip of a mod and copy it to specified folder
        {
            if (ActiveOnly && dataGridView1.SelectedRows.Count > 1)
            {
                MessageBox.Show("Please disable filter before proceeding", "Filter is active", MessageBoxButtons.OK, MessageBoxIcon.Stop);
                return;
            }

            List<string> files = new();
            int modCounter = 0;
            if (!CheckGamePath()) // Abort if game path not set
                return;

            string directoryPath = System.IO.Path.Combine(GamePath, "Data");

            using FolderBrowserDialog folderBrowserDialog = new();
            folderBrowserDialog.Description = "Choose folder to archive the mods to";
            folderBrowserDialog.InitialDirectory = Properties.Settings.Default.BackupDirectory;
            if (folderBrowserDialog.ShowDialog() == DialogResult.OK)
            {
                string selectedFolderPath = folderBrowserDialog.SelectedPath;
                Properties.Settings.Default.BackupDirectory = selectedFolderPath;
                Form LoadScreen = new frmLoading("Archiving mods..."); // Show popup while archive process runs
                LoadScreen.Show();

                foreach (DataGridViewRow row in dataGridView1.SelectedRows)
                {
                    if (row.Cells["PluginName"].Value is not string ModNameRaw) continue;
                    string ModName = ModNameRaw[..ModNameRaw.IndexOf('.')]; // Get current mod name
                    string ModFile = System.IO.Path.Combine(directoryPath, ModName); // Add esp, esm, and archives to files list

                    if (File.Exists(ModFile + ".esp"))
                        files.Add(ModFile + ".esp");

                    if (File.Exists(ModFile + ".esm"))
                        files.Add(ModFile + ".esm");

                    foreach (var textureFile in Directory.EnumerateFiles(directoryPath, ModName + " - textures*.ba2"))
                    {
                        if (File.Exists(textureFile))
                            files.Add(textureFile);
                    }

                    foreach (var mainFile in Directory.EnumerateFiles(directoryPath, ModName + " - main*.ba2"))
                    {
                        if (File.Exists(mainFile))
                            files.Add(mainFile);
                    }

                    if (File.Exists(ModFile + " - voices_en.ba2"))
                        files.Add(ModFile + " - voices_en.ba2");

                    string zipPath = System.IO.Path.Combine(selectedFolderPath, ModName) + ".zip"; // Choose path to Zip it

                    void makeArchive()
                    {
                        toolStripStatusStats.ForeColor = System.Drawing.Color.Red;
                        sbar($"Creating archive for {ModName}");
                        statusStrip1.Refresh();
                        CreateZipFromFiles(files, zipPath); // Make zip
                        foreach (var file in files)
                            activityLog.WriteLog($"Archived {file}");
                        sbar3($"{ModName} archived");
                        activityLog.WriteLog($"Created archive for {ModName} at {zipPath}");
                        statusStrip1.Refresh();
                        modCounter++;
                        files.Clear();
                    }

                    // Check if archive already exists, bail out on user cancel
                    if (File.Exists(zipPath))
                    {
                        DialogResult dlgResult = Tools.ConfirmAction("Overwrite archive?", $"Archive exists - {ModName}", MessageBoxButtons.YesNoCancel);

                        if (dlgResult == DialogResult.Cancel)
                        {
                            LoadScreen.Close();
                            sbar3("Archive creation cancelled");
                            return;
                        }

                        if (dlgResult == DialogResult.No)
                            sbar3($"Archive for {ModName} not created");
                        if (dlgResult == DialogResult.Yes)
                            makeArchive();
                    }
                    else
                        makeArchive();
                }

                LoadScreen.Close();
                toolStripStatusStats.ForeColor = DefaultForeColor;
                sbar($"Archiving complete. {modCounter} Mods archived");
            }
        }

        private void autoResetToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!autoResetToolStripMenuItem.Checked)
            {
                DialogResult DialogResult =
                    MessageBox.Show("This will run every time the app is started - Are you sure?",
                    "This will reset settings made by other mod managers.",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Stop);
                if (DialogResult != DialogResult.Yes)
                    return;
            }

            autoResetToolStripMenuItem.Checked = !autoResetToolStripMenuItem.Checked;
            if (autoResetToolStripMenuItem.Checked)
                ResetDefaults();
            else
                sbar5("");

            Properties.Settings.Default.AutoReset = autoResetToolStripMenuItem.Checked;
            SaveSettings();
        }

        private void autoSortToolStripMenuItem_Click(object sender, EventArgs e)
        {
            autoSortToolStripMenuItem.Checked = !autoSortToolStripMenuItem.Checked;
            Properties.Settings.Default.AutoSort = autoSortToolStripMenuItem.Checked;
            AutoSort = Properties.Settings.Default.AutoSort;
        }

        private void toggleAutoUpdate()
        {
            AutoUpdate = autoUpdateModsToolStripMenuItem.Checked = !AutoUpdate;
            Properties.Settings.Default.AutoUpdate = AutoUpdate;
            SaveSettings();
        }

        private void autoUpdateModsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            toggleAutoUpdate();
        }

        private void BackupAppSettings(bool useDocuments = false)
        {
            string fileName;
            if (!useDocuments)
            {
                using var sfd = new System.Windows.Forms.SaveFileDialog
                {
                    Title = "Export application settings to JSON",
                    Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
                    DefaultExt = "json",
                    FileName = "hstCMMsettings.json",
                    AddExtension = true,
                    OverwritePrompt = true
                };

                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                fileName = sfd.FileName;
            }
            else
                fileName = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "hstCMMsettings.json");

            SaveSettings();
            try
            {
                var dict = GatherSettings();
                var options = new JsonSerializerOptions { WriteIndented = true };
                var json = System.Text.Json.JsonSerializer.Serialize(dict, options);
                File.WriteAllText(fileName, json);
                sbar("Settings exported successfully");
                activityLog.WriteLog($"Application settings exported to {fileName}");
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show(this, "Export failed: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void BackupBlockedMods(bool UseDocuments = false)
        {
            string blockedModsFilePath = System.IO.Path.Combine(Tools.LocalAppDataPath, "BlockedMods.txt");
            BackupFile(blockedModsFilePath, UseDocuments);
        }

        private void BackupContentCatalog(bool useDocuments = false)
        {
            string selectedFolderPath = string.Empty, filePath = System.IO.Path.Combine(Tools.GameAppData, "ContentCatalog.txt");
            BackupFile(filePath, useDocuments);
        }

        private void backupContentCatalogtxtToolStripMenuItem_Click(object sender, EventArgs e)
        {
            BackupContentCatalog();
        }

        private void BackupFile(string file, bool UseDocuments)
        {
            string destinationPath = string.Empty, selectedFolderPath = string.Empty;
            using FolderBrowserDialog folderBrowserDialog = new();
            folderBrowserDialog.Description = $"Choose folder to use to backup {System.IO.Path.GetFileName(file)}";
            folderBrowserDialog.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); // Set initial directory to Documents Directory
            if (!UseDocuments)
            {
                if (folderBrowserDialog.ShowDialog() == DialogResult.OK)
                {
                    selectedFolderPath = folderBrowserDialog.SelectedPath;
                    destinationPath = System.IO.Path.Combine(selectedFolderPath, System.IO.Path.GetFileName(file));
                    if (!File.Exists(file))
                    {
                        MessageBox.Show($"{file} not found", "Source file not found", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        LogError($"Source {file} to be backed up not found");
                        return;
                    }
                }
            }
            else
                destinationPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), System.IO.Path.GetFileName(file));
            try
            {
                if (destinationPath != string.Empty)
                {
                    File.Copy(file, destinationPath, true);
                    sbar($"{file} backed up successfully.");
                    activityLog.WriteLog($"Backup up {file} to {destinationPath}");
                }
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show($"An error occurred while backing up {file}: {ex.Message}", "Backup Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }

        private void BackupLOOTUserlist(bool UseDocuments = false)
        {
            if (Properties.Settings.Default.LOOTPath == "")
                return;
            string filePath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                $"LOOT\\games\\{GameName}\\userlist.yaml");

            BackupFile(filePath, UseDocuments);
            filePath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                $"LOOT\\games\\{GameName}\\group_node_positions.bin");
            BackupFile(filePath, UseDocuments);
        }

        private void BackupPlugins()
        {
            string sourceFileName = System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt");
            string destFileName = sourceFileName + ".bak";

            if (isModified)
            {
                MessageBox.Show("Plugins have been modified\nClick Save to save changes", "Backup not done");
                return;
            }

            try
            {
                File.Copy(sourceFileName, destFileName, true); // overwrite
                sbar("Plugins.txt backed up");
                activityLog.WriteLog($"Backup of {System.IO.Path.GetFileName(sourceFileName)} done to {System.IO.Path.GetFileName(destFileName)}");
            }
            catch (Exception ex)
            {
                LogError("Backup failed " + ex.Message);
                MessageBox.Show($"Error: {ex.Message}", "Backup failed");
            }
        }

        private void BackupProfiles()
        {
            string profilePath = System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName);

            if (Properties.Settings.Default.ProfileFolder == "")
            {
                MessageBox.Show("No profile folder set");
                return;
            }

            if (!Directory.Exists(System.IO.Path.Combine(profilePath, "Backup")))
            {
                Directory.CreateDirectory(System.IO.Path.Combine(profilePath, "Backup"));
            }
            activityLog.WriteLog("Starting profile backup");
            foreach (var item in Directory.EnumerateFiles(profilePath, "*.txt", System.IO.SearchOption.TopDirectoryOnly))
            {
                string fileName = System.IO.Path.GetFileName(item);
                string destinationPath = System.IO.Path.Combine(profilePath, "Backup", fileName);
                File.Copy(item, destinationPath, true);
                activityLog.WriteLog($"Backed up {item} to backup folder {destinationPath}.");
            }
            sbar("Profiles backed up to Backup folder");
        }

        private void backupProfilesToolStripMenuItem_Click(object sender, EventArgs e) // Backup profiles to Backup folder in Profile folder
        {
            BackupProfiles();
        }

        private void blockedModsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            blockedModsToolStripMenuItem.Checked = !blockedModsToolStripMenuItem.Checked;
            Properties.Settings.Default.BlockedView = blockedModsToolStripMenuItem.Checked;
        }

        private void blockedToolStripMenuItem_Click(object sender, EventArgs e)
        {
            blockedToolStripMenuItem.Checked = !blockedToolStripMenuItem.Checked;
            dataGridView1.Columns["Blocked"].Visible = blockedToolStripMenuItem.Checked;
            Properties.Settings.Default.Blocked = blockedToolStripMenuItem.Checked;
        }

        private void blockUnblockToolStripMenuItem_Click(object sender, EventArgs e)
        {
            List<string> blockedMods = new(Tools.BlockedMods());

            // Loop through each selected row
            foreach (DataGridViewRow currentRow in dataGridView1.SelectedRows)
            {
                // Skip new rows
                if (currentRow.IsNewRow)
                    continue;

                currentRow.Cells["Blocked"].Value ??= false;

                // Toggle blocked status
                currentRow.Cells["Blocked"].Value = !(bool)(currentRow.Cells["Blocked"].Value);

                if ((bool)currentRow.Cells["Blocked"].Value) // Add mod to blocked list
                {
                    blockedMods.Add(currentRow.Cells["PluginName"].Value.ToString());
                    currentRow.Cells["ModEnabled"].Value = false;
                    sbar2(currentRow.Cells["PluginName"].Value.ToString() + " blocked");
                    activityLog.WriteLog($"Blocked {currentRow.Cells["PluginName"].Value.ToString()}");
                }
                else // Remove mod from blocked list
                {
                    blockedMods.Remove(currentRow.Cells["PluginName"].Value.ToString());
                    sbar2(currentRow.Cells["PluginName"].Value.ToString() + " unblocked");
                    activityLog.WriteLog($"Unblocked {currentRow.Cells["PluginName"].Value.ToString()}");
                }
            }

            // Write to BlockedMods.txt and update isModified flag. No blank lines.
            File.WriteAllLines(System.IO.Path.Combine(Tools.LocalAppDataPath, "BlockedMods.txt"), blockedMods.Distinct().Where(s => !string.IsNullOrEmpty(s)));
            isModified = true;
            SavePlugins();
        }

        private void btnActiveOnly_Click(object sender, EventArgs e)
        {
            ActiveOnlyToggle();
            dataGridView1.Focus();
        }

        private void btnBottom_Click(object sender, EventArgs e)
        {
            MoveBottom();
        }

        private void btnCancel_Click(object sender, EventArgs e)
        {
            Environment.Exit(0);
        }

        private void btnDown_Click(object sender, EventArgs e)
        {
            MoveDown();
        }

        private void btnLog_Click(object sender, EventArgs e)
        {
            string pathToFile = "";
            if (Properties.Settings.Default.SaveLog)
                pathToFile = System.IO.Path.Combine(string.IsNullOrEmpty(Properties.Settings.Default.LogFileDirectory)
               ? Tools.LocalAppDataPath : Properties.Settings.Default.LogFileDirectory, "Activity Log.txt");
            if (!String.IsNullOrEmpty(pathToFile))
                activityLog.PersistLog(pathToFile);
            ShowLog();
            dataGridView1.Focus();
        }

        private void btnLoot_Click(object sender, EventArgs e)
        {
            RunLOOT(true);
            dataGridView1.Focus();
        }

        private void btnOK_Click(object sender, EventArgs e)
        {
            this.Close();
        }

        private void btnQuit_Click(object sender, EventArgs e)
        {
            System.Windows.Forms.Application.Exit();
        }

        private void RefreshDatagrid()
        {
            RefreshDataGrid();
            btnGroups.Font = new System.Drawing.Font(btnGroups.Font, FontStyle.Regular);
            dataGridView1.Focus();
        }

        private void btnRefresh_Click(object sender, EventArgs e)
        {
            RefreshDatagrid();
        }

        private void btnRun_Click(object sender, EventArgs e)
        {
            RunGame();
        }

        private void btnSave_Click(object sender, EventArgs e)
        {
            SavePlugins();
            //SaveSettings();
            dataGridView1.Focus();
        }

        private void btnTop_Click(object sender, EventArgs e)
        {
            MoveTop();
        }

        private void btnUp_Click(object sender, EventArgs e)
        {
            MoveUp();
        }

        private void DoUpdate()
        {
            UpdatePlugins();
            dataGridView1.Focus();
        }

        private void btnUpdate_Click(object sender, EventArgs e)
        {
            DoUpdate();
        }

        private void ChangeSettings(bool NewSetting)
        {
            var props = Properties.Settings.Default;
            props.ProfileOn = NewSetting;
            Profiles = NewSetting;
            chkProfile.Checked = NewSetting;
            props.AutoSort = NewSetting;
            AutoSort = NewSetting;
            AutoUpdate = props.AutoUpdate;
            props.AutoUpdate = NewSetting;
            props.AutoReset = NewSetting;
            //props.AutoDelccc = NewSetting;
            props.CompareProfiles = NewSetting;
            props.ActivateNew = NewSetting;
            props.LOOTEnabled = NewSetting;
            props.ModStats = NewSetting;
            props.RowHighlight = NewSetting;
            props.StatusStrip = NewSetting;
            props.Resize = NewSetting;
            props.Buttons = NewSetting;

            SaveSettings();
            SetUpMenus();
        }

        private int CheckArchives()
        {
            List<string> archives = [];
            List<string> plugins = [];
            List<string> toDelete = [];

            if (GamePath == "")
                return 0;

            // Build a list of all plugins excluding base game files
            plugins = pluginList.Select(s => s[..^4]).ToList();

            foreach (string file in Directory.EnumerateFiles(System.IO.Path.Combine(GamePath, "Data"), "*.ba2", System.IO.SearchOption.TopDirectoryOnly))
            // Build a list of all .ba2archives
            {
                archives.Add(System.IO.Path.GetFileName(file));
            }

            foreach (string file in Directory.EnumerateFiles(System.IO.Path.Combine(GamePath, "Data"), "*.bsa", System.IO.SearchOption.TopDirectoryOnly))
            // Build a list of all .bsa archives
            {
                archives.Add(System.IO.Path.GetFileName(file));
            }

            try
            {
                List<string> modArchives = archives.Except(tools.BGSArchives()) // Exclude BGS Archives
                    .Select(s => s.Replace(".ba2", string.Empty)) // Remove ".ba2" from archive names
                    .Select(s => s.Replace(".bsa", string.Empty)) // Remove ".bsa" from archive names
                    .ToList();

                foreach (var archive in modArchives) // Check if archive is orphaned
                {
                    if (!plugins.Any(plugin => archive.StartsWith(plugin, StringComparison.OrdinalIgnoreCase))) // If no plugin starts with the archive name
                    {
                        toDelete.Add(System.IO.Path.Combine(GamePath, "Data", archive) + ".ba2");
                        toDelete.Add(System.IO.Path.Combine(GamePath, "Data", archive) + ".bsa");
                    }

                    /*if (archive.EndsWith("_xbox", StringComparison.OrdinalIgnoreCase) ||
                        archive.EndsWith("_ps", StringComparison.OrdinalIgnoreCase))
                    {
                        toDelete.Add(System.IO.Path.Combine(GamePath, "Data", archive) + ".ba2");
                    }*/
                }

                if (toDelete.Count > 0)
                {
                    activityLog.WriteLog($"Checked for orphaned archives - {toDelete.Count} found");
                    Form Orphaned = new frmOrphaned(toDelete);
                    Orphaned.ShowDialog();
                    return toDelete.Count;
                }
                else
                {
                    sbar3("No orphaned archives found");
                    activityLog.WriteLog("No orphaned archives found");
                    return 0;
                }
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show("Error: " + ex.Message);
                return 0;
            }
        }

        private void checkArchivesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            CheckArchives();
        }

        private string CheckCatalog()
        {
            frmCatalogFixer catalogChecker = new();
            activityLog.WriteLog("Starting Catalog Checker");
            catalogChecker.Show();
            sbar4(catalogChecker.CatalogStatus);
            return catalogChecker.CatalogStatus;
        }

        private bool CheckGamePath() // Check if game path is set
        {
            if (String.IsNullOrEmpty(GamePath))
                GamePath = tools.SetGamePath(); // Prompt user to set game path if not set
            if (GamePath == "")
            {
                LogError($"Unable to continue without {GameName} game path");
                MessageBox.Show($"Unable to continue without {GameName} game path");

                if (Profiles)
                    ToggleProfiles();
                return false;
            }
            else
                return true;
        }

        private void CheckUnusedUserlistPlugins()
        {
            // Path to userlist.yaml
            string yamlPath = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                $"LOOT\\games\\{GameName}\\userlist.yaml"
            );

            if (!File.Exists(yamlPath))
            {
                MessageBox.Show("userlist.yaml not found.");
                return;
            }

            // Parse userlist.yaml
            var deserializer = new YamlDotNet.Serialization.DeserializerBuilder().IgnoreUnmatchedProperties().Build();
            var yamlContent = File.ReadAllText(yamlPath);
            var lootConfig = deserializer.Deserialize<Tools.Configuration>(yamlContent);

            // Get plugin names from userlist.yaml
            var yamlPlugins = lootConfig.plugins?.Select(p => p.name).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>();

            // Get current plugins from game data
            var gamePlugins = new HashSet<string>(pluginList, StringComparer.OrdinalIgnoreCase);

            // Find unused plugins (in userlist.yaml but not in game data)
            var unused = yamlPlugins.Except(gamePlugins).ToList();

            // Report results
            if (unused.Count > 0)
            {
                frmGenericTextList unusedForm = new frmGenericTextList(windowTitle: "Unused Plugins in userlist.yaml", textLines: unused);
                unusedForm.Show();
            }
            else
            {
                MessageBox.Show("All plugins in userlist.yaml are present in game data.", "Check Complete");
            }
        }

        private void chkProfile_CheckedChanged(object sender, EventArgs e)
        {
            Profiles = chkProfile.Checked;
            cmbProfile.Enabled = chkProfile.Checked;
        }

        private void cmbProfile_SelectedIndexChanged(object sender, EventArgs e)
        {
            SetCurrentIndex();
            SwitchProfile(System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName, (string)cmbProfile.SelectedItem));
            ResizeForm();
            GetPreviousIndex();
            dataGridView1.Focus();
            ResizeForm();
        }

        private void CompareProfiles()
        {
            compareProfilesToolStripMenuItem.Checked = !compareProfilesToolStripMenuItem.Checked;
            Properties.Settings.Default.CompareProfiles = compareProfilesToolStripMenuItem.Checked;
            SaveSettings();
        }

        private void compareProfilesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            CompareProfiles();
        }

        private void compareGameCustominiToBackupToolStripMenuItem_Click(object sender, EventArgs e)
        {
            sbar3(CheckGameCustom() ? "Same" : "Modified");
        }

        private void configurationToolStripMenuItem_Click(object sender, EventArgs e)
        {
            frmCacheConfig frmCacheConfig = new frmCacheConfig();
            frmCacheConfig.Show();
        }

        private void ConvertLooseFiles(string esm = "", bool useDocuments = true)
        {
            activityLog.WriteLog("Converting loose files to archive(s)");
            returnStatus = 0;
            frmConvertLooseFiles frmCLF = new frmConvertLooseFiles(esm, useDocuments);
            frmCLF.StartPosition = FormStartPosition.CenterScreen;
            frmCLF.ShowDialog();

            if (returnStatus > 0)
            {
                if (Tools.ConfirmAction("Delete Them?", "Loose File Folders Remain", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) == DialogResult.Yes)
                    DeleteLooseFileFolders();
                LooseFilesOnOff(false);
            }
        }

        private void convertLooseFilesModToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ConvertLooseFiles();
            if (returnStatus > 0)
                UpdatePlugins(); // Refresh the plugins list after conversion
        }

        private void creationKitToolStripMenuItem_Click(object sender, EventArgs e)
        {
            const string UserRoot = "HKEY_CURRENT_USER";
            const string Subkey = @"Software\Valve\Steam";
            const string KeyName = UserRoot + "\\" + Subkey;

            string executable = GamePath;
            if (executable != null)
            {
                try
                {
                    SaveSettings();
                    string stringValue = (string)Registry.GetValue(KeyName, "SteamExe", ""); // Get Steam path from Registry
                    var processInfo = new ProcessStartInfo(stringValue, $"-applaunch {Tools.GameLibrary.GetById(Game).CKId}");
                    var process = Process.Start(processInfo);
                    activityLog.WriteLog("Starting Creation Kit");
                    System.Windows.Forms.Application.Exit();
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                    MessageBox.Show(ex.Message);
                }
            }
            else
            {
                MessageBox.Show($"{GameName} path not set");
            }
        }

        private void darkToolStripMenuItem_Click(object sender, EventArgs e)
        {
            darkToolStripMenuItem.Checked = !darkToolStripMenuItem.Checked;
            dataGridView1.EnableHeadersVisualStyles = false;
            Properties.Settings.Default.DarkMode = 1;
            lightToolStripMenuItem.Checked = false;
            systemToolStripMenuItem.Checked = false;
            SetTheme();
            SetThemeMessage();
        }

        private void dataGridView1_CellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            EnableDisable();
        }

        private void dataGridView1_DataError(object sender, DataGridViewDataErrorEventArgs e)
        {
            sbar(e.Exception.Message);
        }

        private void dataGridView1_DragDrop(object sender, DragEventArgs e)
        {
            int ModCounter = 0;

            if (e.Data.GetDataPresent(DataFormats.FileDrop)) // Install mod files on drag drop
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                foreach (var item in files)
                {
                    ModCounter++;
                    if (!InstallMod(item))
                        break;
                    isModified = true;
                    //SavePlugins();
                }
                /*if (AutoSort)
                    RunLOOT(true);*/
                sbar3(ModCounter + " Mods installed");
                return;
            }

            // Convert screen coordinates to client coordinates
            Point clientPoint = dataGridView1.PointToClient(new Point(e.X, e.Y));
            rowIndexOfItemUnderMouseToDrop = dataGridView1.HitTest(clientPoint.X, clientPoint.Y).RowIndex;
            previousRowIndex = rowIndexFromMouseDown;
            newRowIndex = rowIndexOfItemUnderMouseToDrop;
            // If the drag operation was a move, remove and insert the row
            if (e.Effect == DragDropEffects.Move)
            {
                DataGridViewRow rowToMove = e.Data.GetData(typeof(DataGridViewRow)) as DataGridViewRow;
                dataGridView1.Rows.RemoveAt(rowIndexFromMouseDown);
                dataGridView1.Rows.Insert(rowIndexOfItemUnderMouseToDrop, rowToMove);
                isModified = true;
                SavePlugins();
                tempstr = rowToMove.Cells["PluginName"].Value.ToString();
                sbar(tempstr + " moved");
                activityLog.WriteLog($"Row moved: {tempstr}");
            }
        }

        private void UndoLastAction()
        {
            // Only handles 1 level of undo row move
            if (previousRowIndex + newRowIndex == 0)
            {
                activityLog.WriteLog("Nothing to undo");
                sbar("Nothing to undo");
                return; // No move to undo
            }

            DataGridViewRow rowToMove = dataGridView1.Rows[newRowIndex];
            dataGridView1.Rows.RemoveAt(newRowIndex);
            dataGridView1.Rows.Insert(previousRowIndex, rowToMove);
            previousRowIndex = newRowIndex = 0;
            isModified = true;
            SavePlugins();
            tempstr = rowToMove.Cells["PluginName"].Value.ToString();
            sbar(tempstr + " moved back");
            activityLog.WriteLog($"Undo - Row moved back: {tempstr}");
        }

        private void dataGridView1_DragEnter(object sender, DragEventArgs e) // Handle drag and drop of files into the DataGridView
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
                e.Effect = DragDropEffects.Copy;
            else
                e.Effect = DragDropEffects.None;
        }

        private void dataGridView1_DragOver(object sender, DragEventArgs e)
        {
            e.Effect = DragDropEffects.Move;
        }

        private void UpdateSort()
        {
            DoUpdate();
            RunLOOT(true);
            dataGridView1.Focus();
        }

        private void dataGridView1_KeyDown(object sender, KeyEventArgs e) // Keyboard shortcuts
        {
            switch (e.KeyCode)
            {
                case Keys.Delete:
                    if (dataGridView1.CurrentRow != null) // Prevent null reference exception
                        dataGridView1.Rows.RemoveAt(dataGridView1.CurrentRow.Index);
                    break;

                case Keys.S:
                    MoveDown();
                    break;

                case Keys.W:
                    MoveUp();
                    break;

                case Keys.A:
                    MoveTop();
                    break;

                case Keys.B:
                    UpdateSort();
                    break;

                case Keys.C:
                    RefreshDatagrid();
                    break;

                case Keys.D:
                    MoveBottom();
                    break;

                case Keys.Space:
                    EnableDisable();
                    break;

                case Keys.E:
                    EnableDisable();
                    break;

                case Keys.F:
                    txtSearchBox.Focus();
                    break;

                case Keys.Q:
                    ActiveOnlyToggle();
                    dataGridView1.Focus();
                    break;

                case Keys.R:
                    RunGame();
                    break;

                case Keys.T:
                    if (dataGridView1.Rows.Count > 0)
                    {
                        if (ActiveOnly)
                            ActiveOnlyToggle();
                        // Clear any previous selections
                        dataGridView1.ClearSelection();

                        // Select the first row
                        dataGridView1.Rows[0].Selected = true;
                        dataGridView1.CurrentCell = dataGridView1.Rows[0].Cells[1];

                        // Scroll the view directly to the top row
                        dataGridView1.FirstDisplayedScrollingRowIndex = 0;
                    }
                    break;

                case Keys.G:
                    if (dataGridView1.Rows.Count > 0)
                    {
                        if (ActiveOnly)
                            ActiveOnlyToggle();
                        // Clear any previous selections
                        dataGridView1.ClearSelection();

                        // Get the index of the last row
                        int lastRowIndex = dataGridView1.Rows.Count - 1;

                        // Select the last row
                        dataGridView1.Rows[lastRowIndex].Selected = true;
                        dataGridView1.CurrentCell = dataGridView1.Rows[lastRowIndex].Cells[1];

                        // Scroll the view directly to the bottom row
                        dataGridView1.FirstDisplayedScrollingRowIndex = lastRowIndex;
                    }
                    break;

                case Keys.V:
                    DoUpdate();
                    break;

                case Keys.X:
                    System.Windows.Forms.Application.Exit();
                    break;

                case Keys.Z:
                    if (e.Control) // Detect Ctrl+Z
                    {
                        UndoLastAction();
                    }
                    else
                    {
                        RunLOOT(true); // Sort
                        dataGridView1.Focus();
                    }
                    break;

                case Keys.F12:
                    MessageBox.Show("F12 pressed, operation cancelled");
                    break;
            }
        }

        private void dataGridView1_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
                contextMenuDatagrid.Show(this, new Point(e.X, e.Y));

            // Get the index of the item the mouse is below
            rowIndexFromMouseDown = dataGridView1.HitTest(e.X, e.Y).RowIndex;
            if (rowIndexFromMouseDown != -1)
            {
                // Remember the point where the mouse down occurred
                System.Drawing.Size dragSize = SystemInformation.DragSize;
                dragBoxFromMouseDown = new System.Drawing.Rectangle(new Point(e.X - (dragSize.Width / 2), e.Y - (dragSize.Height / 2)), dragSize);
            }
            else
            {
                dragBoxFromMouseDown = System.Drawing.Rectangle.Empty;
            }
        }

        private void dataGridView1_MouseMove(object sender, MouseEventArgs e)
        {
            if ((e.Button & MouseButtons.Left) == MouseButtons.Left)
            {
                // If the mouse moves outside the rectangle, start the drag
                try
                {
                    if (dragBoxFromMouseDown != System.Drawing.Rectangle.Empty && !dragBoxFromMouseDown.Contains(e.X, e.Y))
                    {
                        DragDropEffects dropEffect = dataGridView1.DoDragDrop(dataGridView1.Rows[rowIndexFromMouseDown], DragDropEffects.Move);
                    }
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                }
            }
        }

        private void dataGridView1_Sorted(object sender, EventArgs e)
        {
            sbar("Plugins sorted - saving changes disabled - Refresh to enable saving");
            toolStripStatusStats.ForeColor = System.Drawing.Color.Red;
            btnSave.Enabled = false;
            saveToolStripMenuItem.Enabled = false;
            GridSorted = true;
        }

        private bool Delccc(bool noErrorLog = false) // true to log delete failed
        {
            try
            {
                string ccc = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", GameName, $"{GameName}.ccc");
                if (File.Exists(ccc))
                {
                    tools.DeleteFileToBin(ccc);
                    sbar3($"{GameName}.ccc deleted");
                    activityLog.WriteLog($"GameName.ccc deleted");
                    return true;
                }
                else
                {
                    sbar3($"{GameName}.ccc not found");
                    if (noErrorLog)
                        activityLog.WriteLog($"{GameName}.ccc not found");
                    return false;
                }
            }
            catch (Exception ex)
            {
                LogError("Error deleting .ccc file " + ex.Message);
                return false;
            }
        }

        private void deleteBlockedModstxtToolStripMenuItem_Click(object sender, EventArgs e)
        {
            try
            {
                tools.DeleteFileToBin(System.IO.Path.Combine(Tools.LocalAppDataPath, "BlockedMods.txt"));
                Tools.BlockedMods(); // Refresh blocked mods list
                InitDataGrid();
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show("Error deleting BlockedMods.txt: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void deleteContentCatalogtxtToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (Tools.ConfirmAction("Are you sure you want to delete ContentCatalog.txt?",
                "This will delete ContentCatalog.txt", MessageBoxButtons.YesNo) == DialogResult.No)
                return;
            tools.DeleteFileToBin(System.IO.Path.Combine(Tools.GameAppData, "ContentCatalog.txt"));
        }

        private void DeleteLines()
        {
            foreach (DataGridViewRow row in dataGridView1.SelectedRows)
            {
                // Check if the row is not a new row
                if (!row.IsNewRow)
                {
                    activityLog.WriteLog($"Deleting {row.Cells["PluginName"].Value} from Plugins.txt");
                    dataGridView1.Rows.Remove(row);
                }
            }

            isModified = true;
        }

        private void deleteLooseFileFoldersToolStripMenuItem_Click(object sender, EventArgs e)
        {
            sbar3($"Folders Deleted: {DeleteLooseFileFolders().ToString()}");
        }

        private void deleteCustominiToolStripMenuItem_Click(object sender, EventArgs e)
        {
            try
            {
                var GameCustomINIPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "My Games", GameName, $"{GameName}Custom.ini");
                if (File.Exists(GameCustomINIPath))
                {
                    tools.DeleteFileToBin(GameCustomINIPath);
                    sbar3($"{GameName}Custom.ini deleted");
                }
                else
                    sbar3($"{GameName}Custom.ini not found");
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show(ex.Message);
            }
        }

        private void deleteToolStripMenuItem_Click(object sender, EventArgs e) // Log Delete
        {
            if (activityLog is null)
                return;
            activityLog.DeleteLog();
            activityLog.Dispose();
            rtbLog.Clear();
            if (log)
                EnableLog();
        }

        private void DetectApps()
        {
            /*if (!File.Exists(Path.Combine(GamePath, "CreationKit.exe"))) // Hide option to launch CK if not found
                creationKitToolStripMenuItem.Visible = false;*/

            if (!File.Exists(System.IO.Path.Combine(GamePath, "sfse_loader.exe")))
            {
                gameVersionSFSEToolStripMenuItem.Visible = false;
                sFSEPluginsEnableDisableToolStripMenuItem.Visible = false;
            }
            GameVersionDisplay();

            if (Properties.Settings.Default.MO2Path == "")
                mO2ToolStripMenuItem.Visible = false;

            if (Properties.Settings.Default.xEditPath == "")
                xEditToolStripMenuItem.Visible = false;

            if (string.IsNullOrEmpty(Properties.Settings.Default.LOOTPath) &&
                File.Exists(@"C:\Program Files\LOOT\LOOT.exe")) // Try to detect LOOT if installed in default location
                Properties.Settings.Default.LOOTPath = @"C:\Program Files\LOOT\LOOT.exe";

            // Hide menu items if LOOTPath is unset
            bool lootPathIsEmpty = string.IsNullOrEmpty(Properties.Settings.Default.LOOTPath);
            toolStripMenuLOOTToggle.Visible = !lootPathIsEmpty;
            autoSortToolStripMenuItem.Visible = !lootPathIsEmpty;
            toolStripMenuLoot.Visible = !lootPathIsEmpty;
            toolStripMenuLootSort.Visible = !lootPathIsEmpty;

            // Unhide Star UI Configurator menu if found
            if (!File.Exists(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", GameName, "Data",
                "StarUI Configurator.bat")))
                starUIConfiguratorToolStripMenuItem.Visible = false;
        }

        private void directoriesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            frmOptions fd = new();
            fd.Show();
            if (returnStatus == 1)
            {
                SetUpMenus();
            }
        }

        private void DisableAll()
        {
            foreach (DataGridViewRow row in dataGridView1.Rows)
                row.Cells["ModEnabled"].Value = false;

            sbar2("All mods disabled");
            isModified = true;
            SavePlugins();
            activityLog.WriteLog("All mods disabled");
        }

        private void disableAllToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (ActiveOnly)
                ActiveOnlyToggle();
            ChangeSettings(false);
            disableAllWarnings();
            NoWarn = false;
            Properties.Settings.Default.NoWarn = false;
            SaveSettings();
            activityLog.WriteLog("Disabling all settings");
            sbar5("");
        }

        private void disableAllWarnings()
        {
            disableAllWarningToolStripMenuItem.Checked = Properties.Settings.Default.NoWarn = NoWarn = false;
            activityLog.WriteLog("Disable all warnings set to " + NoWarn.ToString());
        }

        private void disableAllWarningToolStripMenuItem_Click(object sender, EventArgs e)
        {
            disableAllWarningToolStripMenuItem.Checked = !disableAllWarningToolStripMenuItem.Checked;
            Properties.Settings.Default.NoWarn = disableAllWarningToolStripMenuItem.Checked;
            NoWarn = disableAllWarningToolStripMenuItem.Checked;
            activityLog.WriteLog("Disable all warnings set to " + NoWarn.ToString());
        }

        private void DisableLog()
        {
            if (activityLog != null)
            {
                activityLog.Dispose();
                activityLog = null;
            }
            log = false;
            Properties.Settings.Default.Log = false;
            toggleToolStripMenuItem.Checked = false;
            btnLog.Font = new System.Drawing.Font(btnLog.Font, log ? FontStyle.Bold : FontStyle.Regular);
        }

        private void displayAllSettingsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            List<string> settingsList = new();

            settingsList.Add("Application Settings:");

            var settings = Properties.Settings.Default;
            var props = settings.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public);

            foreach (var prop in props)
            {
                try
                {
                    var value = prop.GetValue(settings, null);
                    settingsList.Add($"{prop.Name}: {value}");
                }
                catch
                {
                    settingsList.Add($"{prop.Name}: <error reading value>");
                }
            }

            frmGenericTextList das = new("Application Settings", settingsList);
            das.Show();
        }

        private void documentationToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.OpenUrl(@"Documentation\Index.htm");
        }

        private void downloadsToolStripMenuItem_Click(object sender, EventArgs e) // Open Downloads Directory
        {
            string downloadsDirectory = Properties.Settings.Default.DownloadsDirectory;
            if (!string.IsNullOrEmpty(downloadsDirectory))
                Tools.OpenDirectory(downloadsDirectory);
            else
                MessageBox.Show("It will be set after a mod has been installed.", "Downloads directory not set.",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void editBlockedModstxtToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.OpenFile(System.IO.Path.Combine(Tools.LocalAppDataPath, "BlockedMods.txt"));
            MessageBox.Show("Click OK to refresh");
            isModified = true;
            RefreshDataGrid();
        }

        private void editContentCatalogtxtToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.OpenFile(Tools.GetCatalogPath());
        }

        private void editLOOTUserlistyamlToolStripMenuItem_Click(object sender, EventArgs e)
        {
            string LOOTPath = Properties.Settings.Default.LOOTPath;
            if (string.IsNullOrEmpty(LOOTPath)) // Check if LOOT path is set
                return;
            CheckUnusedUserlistPlugins();
            Tools.OpenFile(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                System.IO.Path.Combine("LOOT", "games", GameName, "Userlist.yaml")));
            MessageBox.Show("Click OK to refresh");
            ReadLOOTGroups();
            RefreshDataGrid();
        }

        private void editCustominiToolStripMenuItem_Click(object sender, EventArgs e)
        {
            tempstr = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "My Games", GameName, $"{GameName}Custom.ini");
            if (File.Exists(tempstr))
                Tools.OpenFile(tempstr);
            else
                if (Tools.ConfirmAction($"Create File?", $"{GameName}Custom.ini not found", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    File.Create(tempstr).Close();
                    if (File.Exists(tempstr))
                        Tools.OpenFile(tempstr);
                }
        }

        private void enableAchievementSafeOnlyToolStripMenuItem_Click(object sender, EventArgs e) // Experimental. Should probably remove
        {
            if (Tools.ConfirmAction("Do you want to continue",
                "Warning - this will alter your current load order to achievement friendly mods only",
                MessageBoxButtons.YesNo) == DialogResult.No)
                return;
            if (dataGridView1.Columns["Achievements"].Visible == false)
            {
                Properties.Settings.Default.Achievements = true;
                SaveSettings();
                SetupColumns();
            }
            RefreshDataGrid();
            bool ActiveOnlyStatus = ActiveOnly;
            DisableAll();
            if (ActiveOnly)
                ActiveOnlyToggle();

            for (int i = 0; i < dataGridView1.Rows.Count; i++)
            {
                if ((string)dataGridView1.Rows[i].Cells["Achievements"].Value == "Yes")
                    dataGridView1.Rows[i].Cells["ModEnabled"].Value = true;
            }

            if (ActiveOnlyStatus)
                ActiveOnlyToggle();
            sbar2("All achievement friendly mods enabled");
            isModified = true;
            SavePlugins();
            activityLog.WriteLog("Achievement friendly mods enabled");
        }

        private void EnableAll()
        {
            if (ActiveOnly)
                ActiveOnlyToggle();

            foreach (DataGridViewRow row in dataGridView1.Rows)
                row.Cells["ModEnabled"].Value = true;

            sbar2("All mods enabled");
            isModified = true;
            SavePlugins();
            activityLog.WriteLog("All mods enabled");
        }

        private void EnableAllSettings(bool silent = false)
        {
            if (!silent)
                if (Tools.ConfirmAction("Enable All settings?", "This will turn on a most of the Tools menu settings and reset ini settings",
        MessageBoxButtons.YesNo, MessageBoxIcon.Exclamation) == DialogResult.Yes)
                {
                    ChangeSettings(true);
                    activityLog.WriteLog("Enabling all settings");
                    ResetDefaults();
                    ShowRecommendedColumns();
                    modStatsToolStripMenuItem.Checked = true;
                    Properties.Settings.Default.ModStats = true;
                    if (!timer2.Enabled)
                        ToggleTime();
                }
            if (Properties.Settings.Default.LOOTEnabled)
                ReadLOOTGroups();

            if (!ActiveOnly)
                ActiveOnlyToggle();

            if (compactViewToolStripMenuItem.Checked)
            {
                compactViewToolStripMenuItem.Checked = Properties.Settings.Default.CompactView = false;
                CompactView();
            }

            ToggleButtons(true);

            /*if (!Properties.Settings.Default.ModStats)
                ToggleModStats();
            RefreshDataGrid();*/
        }

        private void enableAllToolStripMenuItem_Click(object sender, EventArgs e)
        {
            EnableAllSettings();
        }

        private void EnableDisable()
        {
            if (GridSorted || dataGridView1.CurrentRow?.Cells["PluginName"].Value is null)
                return;
            try
            {
                if (!BlockedCheck())
                    return;

                foreach (var row in dataGridView1.SelectedRows)
                {
                    DataGridViewRow currentRow = (DataGridViewRow)row;
                    currentRow.Cells["ModEnabled"].Value = !(bool)(currentRow.Cells["ModEnabled"].Value);
                }

                activityLog.WriteLog($"Enable/Disable mod: {dataGridView1.CurrentRow.Cells["PluginName"].Value}," +
                    $" {dataGridView1.CurrentRow.Cells["ModEnabled"].Value}");
                isModified = true;
                SavePlugins();
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
            }
        }

        private void EnableLog()
        {
            tempstr = Properties.Settings.Default.LogFileDirectory;
            if (tempstr == "")
                tempstr = Tools.LocalAppDataPath;
            activityLog = new();
            log = true;
            activityLog.LogRichTextBox = rtbLog; // reference the RichTextBox in TableLayoutPanel
        }

        private void enableSplashScreenToolStripMenuItem_Click(object sender, EventArgs e)
        {
            enableSplashScreenToolStripMenuItem.Checked = Properties.Settings.Default.LoadScreenEnabled = !enableSplashScreenToolStripMenuItem.Checked;
            SaveSettings();
        }

        private void exitToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SaveSettings();
            System.Windows.Forms.Application.Exit();
        }

        private void frmLoadOrder_FormClosing(object sender, FormClosingEventArgs e)
        {
            SaveWindowSettings();

            if (isModified)
                SavePlugins();
            Properties.Settings.Default.SearchText = txtSearchBox.Text;
            Properties.Settings.Default.LastRow = SetCurrentIndex();
            SaveSettings();
            string pathToFile = string.Empty;
            if (log)
            {
                activityLog.WriteLog("Shutting down");
                if (Properties.Settings.Default.SaveLog)
                    pathToFile = System.IO.Path.Combine(string.IsNullOrEmpty(Properties.Settings.Default.LogFileDirectory)
                   ? Tools.LocalAppDataPath : Properties.Settings.Default.LogFileDirectory, "Activity Log.txt");
                if (!String.IsNullOrEmpty(pathToFile))
                    activityLog.PersistLog(pathToFile);
            }
        }

        private async void frmLoadOrder_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F12)
            {
                sbar3("Operation Stopped.");
                try
                {
                    cancellationTokenSource?.Cancel(); // Signal cancellation
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                }
            }
        }

        private void frmLoadOrder_Load(object sender, EventArgs e) // Do some initialisation when the form loads
        {
            this.Location = Properties.Settings.Default.WindowLocation;
            this.Size = Properties.Settings.Default.WindowSize;

            // Check if the form's bounds are within any screen's working area
            foreach (Screen screen in Screen.AllScreens)
            {
                if (!screen.WorkingArea.Contains(this.Bounds))
                {
                    System.Drawing.Rectangle screenBounds = Screen.FromControl(this).WorkingArea;

                    // Adjust the form's position to ensure it stays within the screen bounds
                    int newX = Math.Max(screenBounds.Left, Math.Min(this.Left, screenBounds.Right - this.Width));
                    int newY = Math.Max(screenBounds.Top, Math.Min(this.Top, screenBounds.Bottom - this.Height));
                    this.Location = new Point(newX, newY);
                    Properties.Settings.Default.WindowLocation = this.Location;
                    Properties.Settings.Default.WindowSize = this.Size;
                    SaveSettings();
                }
            }

            int minWidth = 1840; // Set minimum width
            int minHeight = 800; // Set minimum height

            if (this.Width < minWidth || this.Height < minHeight)
            {
                this.Size = new System.Drawing.Size(minWidth, minHeight);
                this.Location = new Point
                (
                    (Screen.PrimaryScreen.WorkingArea.Width - this.Width) / 2,
                     (Screen.PrimaryScreen.WorkingArea.Height - this.Height) / 2
                );
            }

            progressBar1.Width = 400; // Set the width of the progress bar
            progressBar1.Height = 50; // Set the height of the progress bar
            progressBar1.Location = new Point((this.ClientSize.Width - progressBar1.Width) / 2, (this.ClientSize.Height - progressBar1.Height) / 2);

            // Enable double buffering for DataGridView
            typeof(DataGridView)
                .GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?.SetValue(dataGridView1, true, null);
        }

        private void frmLoadOrder_Resize(object sender, EventArgs e)
        {
            progressBar1.Location = new Point((this.ClientSize.Width - progressBar1.Width) / 2, (this.ClientSize.Height - progressBar1.Height) / 2);
        }

        private void frmLoadOrder_Shown(object sender, EventArgs e)
        {
            SetupJumpList();
            if (Properties.Settings.Default.Resize)
                ResizeForm();
            dataGridView1.Focus();
        }

        private void gameSelectToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool profilesEnabled = Profiles;
            if (Profiles)
                ToggleProfiles();
            frmGameSelect gameSelectForm = new frmGameSelect();
            gameSelectForm.StartPosition = FormStartPosition.CenterScreen;
            returnStatus = 0;
            gameSelectForm.ShowDialog();
            if (returnStatus == 0)
            {
                MessageBox.Show("App will restart. Profiles and Catalog Auto-Restore Disabled", "Restart Required",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                if (GameVersion != MS)
                {
                    if (GamePath == "")
                        GamePath = tools.SetGamePath();
                }
                else
                {
                    if (Properties.Settings.Default.GamePathMS == "")
                        tools.SetGamePathMS();
                    GamePath = Properties.Settings.Default.GamePathMS;
                }
                Properties.Settings.Default.AutoRestore = false;
                SaveSettings();

                tools.RestartApp("Switching Game");
            }
            else
            {
                if (profilesEnabled)
                    ToggleProfiles();
            }
        }

        private void GameVersionDisplay()
        {
            string version = GameVersion switch
            {
                Steam => "Steam",
                MS => "MS",
                Custom => $"Custom - {Properties.Settings.Default.CustomEXE}",
                SFSE => "SFSE",
                _ => "Unknown game version"
            };

            sbar2(version);
        }

        private bool SFSEswitch()
        {
            if (GameVersion == MS)
                if (GameSwitchWarning())
                    return false;

            if (File.Exists(System.IO.Path.Combine(GamePath, "sfse_loader.exe")))
            {
                gameVersionSFSEToolStripMenuItem.Checked = true;
                toolStripMenuSteam.Checked = false;
                toolStripMenuMS.Checked = false;
                toolStripMenuCustom.Checked = false;
                GameVersion = SFSE;
                GamePath = Properties.Settings.Default.GamePath;
                UpdateGameVersion();
                return true;
            }
            else
            {
                MessageBox.Show($"SFSE doesn't seem to be installed or {GameName} path not set", "Unable to switch to SFSE",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                GameVersion = Steam;
                toolStripMenuSteam.Checked = true;
                toolStripMenuMS.Checked = false;
                toolStripMenuCustom.Checked = false;
                gameVersionSFSEToolStripMenuItem.Checked = false;
                return false;
            }
        }

        private void gameVersionSFSEToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SFSEswitch();
        }

        private Dictionary<string, object?> GatherSettings()
        {
            var result = new Dictionary<string, object?>();

            // Iterate properties defined in the Settings designer
            foreach (SettingsProperty prop in Properties.Settings.Default.Properties)
            {
                // Only export user-scoped writable settings
                if (prop.Attributes.Contains(typeof(UserScopedSettingAttribute)))
                {
                    var name = prop.Name;
                    try
                    {
                        var value = Properties.Settings.Default[name];
                        result[name] = value;
                    }
                    catch
                    {
                        // If a property fails to read, include a null placeholder
                        result[name] = null;
                    }
                }
            }

            return result;
        }

        private void ArchivesGen(bool saveToCommon = false)
        {
            //List<string> plugins = tools.GetPluginList(Game).Select(p => Path.GetFileNameWithoutExtension(p)).ToList();

            List<string> ba2Archives = Directory.EnumerateFiles(System.IO.Path.Combine(GamePath, "Data"), "*.ba2")
                .Select(p => System.IO.Path.GetFileNameWithoutExtension(p)).ToList();
            List<string> bsaArchives = Directory.EnumerateFiles(System.IO.Path.Combine(GamePath, "Data"), "*.bsa")
                .Select(p => System.IO.Path.GetFileNameWithoutExtension(p)).ToList();
            List<string> bgsArchives = new List<string>();
            List<string> allArchives = ba2Archives.Concat(bsaArchives).ToList();
            string GameFolder = Tools.GameLibrary.GetById(Game).ExcludeFile;

            foreach (string fileName in allArchives)
            {
                foreach (string plugin in pluginList.Select(s => System.IO.Path.GetFileNameWithoutExtension(s)))
                {
                    if (fileName.StartsWith(plugin))
                        bgsArchives.Add(fileName);
                    //break; // Found a match, skip to next fileName
                }
            }
            bgsArchives = allArchives.Except(bgsArchives).ToList();
            List<string> modifiedLines = new(bgsArchives.Select(line => line +
                Tools.GameLibrary.GetById(Game).ArchiveFormat));

            System.Windows.Forms.SaveFileDialog saveDialog = new()
            {
                InitialDirectory = Tools.CommonFolder,
                Filter = "Txt File|*.txt",
                Title = "Create Game Archives.txt",
                FileName = Tools.GameLibrary.GetById(Game).ExcludeFile + " Archives.txt"
            };

            if (saveToCommon)
                saveDialog.FileName = System.IO.Path.Combine(Tools.CommonFolder, saveDialog.FileName);
            else
            {
                if (saveDialog.ShowDialog() != DialogResult.OK || string.IsNullOrEmpty(saveDialog.FileName))
                    return;
            }

            try
            {
                File.WriteAllLines(saveDialog.FileName, modifiedLines);
                activityLog.WriteLog($"Archives file generated with {modifiedLines.Count} entries");
                MessageBox.Show($"Archives file generated with {modifiedLines.Count} entries", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show("Error writing Archives file: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void generateBGSArchivestxtToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ArchivesGen();
        }

        private void ExcludeGen(bool saveToCommon = false)
        {
            if (string.IsNullOrEmpty(GamePath) || !Directory.Exists(GamePath))
            {
                MessageBox.Show("Game path not set or invalid.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            string[] patterns = { "*.esm", "*.esl", "*.esp" }; // Build a list of mod files
            List<string> excludefiles = new();
            foreach (var pattern in patterns)
            {
                var modFiles = Directory.EnumerateFiles(System.IO.Path.Combine(GamePath, "Data"), pattern, System.IO.SearchOption.TopDirectoryOnly);
                foreach (var modFile in modFiles)
                {
                    excludefiles.Add(System.IO.Path.GetFileName(modFile));
                }
            }
            foreach (var row in dataGridView1.Rows) // Remove installed mods from the list
            {
                excludefiles.Remove(((DataGridViewRow)row).Cells["PluginName"].Value.ToString());
            }

            System.Windows.Forms.SaveFileDialog saveDialog = new()
            {
                InitialDirectory = Tools.CommonFolder,
                Filter = "Txt File|*.txt",
                Title = "Create Game Exclude File",
                FileName = Tools.CommonFolder + "\\" + (Tools.GameLibrary.GetById(Game).ExcludeFile + " Exclude.txt")
            };

            if (saveToCommon)
                saveDialog.FileName = System.IO.Path.Combine(Tools.CommonFolder, saveDialog.FileName);
            else
            {
                if (saveDialog.ShowDialog() != DialogResult.OK || string.IsNullOrEmpty(saveDialog.FileName))
                    return;
            }

            try
            {
                using (StreamWriter writer = new StreamWriter(saveDialog.FileName))
                {
                    foreach (var item in excludefiles)
                    {
                        writer.WriteLine(System.IO.Path.GetFileName(item));
                    }
                }
                activityLog.WriteLog($"Exclude file generated with {excludefiles.Count} entries");
                MessageBox.Show($"Exclude file generated with {excludefiles.Count} entries", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show("Error writing Exclude file: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void generateExcludeFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ExcludeGen();
        }

        private void generateTestPluginstxtToolStripMenuItem_Click(object sender, EventArgs e)
        {
            const int Count = 5000;
            const int MinLength = 8;
            const int MaxLength = 16;
            var rand = new Random();
            var set = new HashSet<string>();
            var chars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
            using var writer = new StreamWriter(System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName, "unique_plugins.txt"));

            while (set.Count < Count)
            {
                int len = rand.Next(MinLength, MaxLength + 1);
                var arr = new char[len];
                for (int i = 0; i < len; i++)
                    arr[i] = chars[rand.Next(chars.Length)];
                var entry = new string(arr) + ".esm";
                if (set.Add(entry))
                    writer.WriteLine(entry);
            }
            sbar("unique_plugins.txt created.");
        }

        private void GetProfiles()
        {
            string ProfileFolder = "";

            if (!Profiles)
                return;
            cmbProfile.Items.Clear();
            ProfileFolder = string.IsNullOrEmpty(ProfileFolder)
                ? System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName) : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

            try
            {
                foreach (var profileName in Directory.EnumerateFiles(ProfileFolder, "*.txt", System.IO.SearchOption.TopDirectoryOnly))
                {
                    cmbProfile.Items.Add(profileName[(profileName.LastIndexOf('\\') + 1)..]);
                }

                int index = cmbProfile.Items.IndexOf(Properties.Settings.Default.LastProfile);
                if (index != -1)
                {
                    cmbProfile.SelectedIndex = index;
                    LastProfile = cmbProfile.Items[index].ToString();
                }
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
            }
        }

        private void githubLatestReleaseToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.OpenUrl("https://github.com/hst12/Starfield-Creations-Mod-Manager-and-Catalog-Fixer/releases/latest");
        }

        private void HideAllColumns()
        {
            ShowHideColumns(false);
        }

        private void HideLogRow()
        {
            rtbLog.Visible = false;
            rtbLog.Dock = DockStyle.None;
            rtbLog.Height = 0;
            tableLayoutPanel1.RowStyles[2].SizeType = SizeType.Percent; // Set datagrid display height
            tableLayoutPanel1.RowStyles[2].Height = 100f;
            tableLayoutPanel1.RowStyles[3].SizeType = SizeType.AutoSize; // Set log display height
            ResizeForm();
        }

        private void InitDataGrid()
        {
            int enabledCount = 0, IndexCount = 1, i, versionDelimiter, dotIndex,
                webskipchars = Tools.GameLibrary.GetById(Game).WebSkipChars;

            double totalFileSize = 0;

            string loText = System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt"),
                   LOOTPath = Properties.Settings.Default.LOOTPath, pluginName, rawVersion;

            List<string> CreationsPlugin = [], CreationsTitle = [], CreationsFiles = [], CreationsVersion = new();
            List<bool> AchievementSafe = new();
            List<long> TimeStamp = new(), FileSize = new();
            List<string> CreationsID = new(), blockedMods = Tools.BlockedMods();
            DateTime start = new(1970, 1, 1, 0, 0, 0, 0);

            // Cache the visibility of columns checked repeatedly.
            bool isGroupVisible = dataGridView1.Columns["Group"]?.Visible ?? false;
            bool isDescriptionVisible = dataGridView1.Columns["Description"]?.Visible ?? false;
            bool isVersionVisible = dataGridView1.Columns["Version"]?.Visible ?? false;
            bool isAuthorVersionVisible = dataGridView1.Columns["AuthorVersion"]?.Visible ?? false;
            bool isTimeStampVisible = dataGridView1.Columns["TimeStamp"]?.Visible ?? false;
            bool isAchievementsVisible = dataGridView1.Columns["Achievements"]?.Visible ?? false;
            bool isFilesVisible = dataGridView1.Columns["Files"]?.Visible ?? false;
            bool isFileSizeVisible = dataGridView1.Columns["FileSize"]?.Visible ?? false;
            bool isIndexVisible = dataGridView1.Columns["Index"]?.Visible ?? false;
            bool isModifiedVisible = dataGridView1.Columns["LastModified"]?.Visible ?? false;
            bool rowHighlight = Properties.Settings.Default.RowHighlight;
            bool modEnabled;
            string json = "";

            // Cache colours.
            var colorMode = Properties.Settings.Default.DarkMode switch
            {
                0 => SystemColorMode.Classic,
                1 => SystemColorMode.Dark,
                2 => SystemColorMode.System,
                _ => SystemColorMode.Classic
            };

            bool darkMode =
                colorMode == SystemColorMode.Dark ||
                (colorMode == SystemColorMode.System &&
                 System.Windows.Forms.Application.SystemColorMode == SystemColorMode.Dark);

            var rowColour = darkMode
                ? System.Drawing.Color.SlateGray
                : System.Drawing.Color.AntiqueWhite;


            if (File.Exists(Tools.GetCatalogPath()))
                json = File.ReadAllText(Tools.GetCatalogPath()); // Read Catalog
            var bethFilesSet = new HashSet<string>(tools.BethFiles); // Read files to exclude

            if (!File.Exists(loText))
            {
                sbar("Plugins.txt not found");
                return;
            }
            string[] lines = File.ReadAllLines(loText);  // Read Plugins.txt

            sbar("Loading...");
            sbar3("");
            statusStrip1.Refresh();

            btnSave.Enabled = true;
            saveToolStripMenuItem.Enabled = true;

            dataGridView1.SuspendLayout(); // Suspend UI updates to avoid redraw for every row addition.
            dataGridView1.Rows.Clear();
            SetColumnVisibility(false, toolStripMenuCreationsID, dataGridView1.Columns["CreationsID"]); // Temporarily turn off these columns
            SetColumnVisibility(false, uRLToolStripMenuItem, dataGridView1.Columns["URL"]);

            try
            {
                var data = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Tools.Creation>>(json);
                data.Remove("ContentCatalog"); // Remove header

                foreach (var kvp in data)
                {
                    var item = kvp.Value;
                    var files = item.Files;

                    // Collect detail info for each .esm file. Handles Creation mod packs with multiple plugins.
                    foreach (var file in files.Where(f =>
                        f.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".esp", StringComparison.OrdinalIgnoreCase)))
                    {
                        CreationsPlugin.Add(file);
                        CreationsTitle.Add(item.Title);
                        CreationsVersion.Add(item.Version);
                        CreationsFiles.Add(string.Join(", ", files));
                        AchievementSafe.Add(item.AchievementSafe);
                        TimeStamp.Add(item.Timestamp);
                        CreationsID.Add(kvp.Key);
                        FileSize.Add(item.FilesSize);
                    }
                }
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
            }

            // Pre-build a dictionary for quick lookup from plugin name (.esm and .esp) to index
            var creationLookup = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (i = 0; i < CreationsPlugin.Count; i++)
            {
                creationLookup.TryAdd(CreationsPlugin[i], i);
            }

            progressBar1.Maximum = lines.Count();
            progressBar1.Value = 0;
            progressBar1.Show();

            List<DataGridViewRow> rowBuffer = new List<DataGridViewRow>();

            foreach (var line in lines)
            {
                // Skip empty lines, excluded lines or comments.
                if (string.IsNullOrEmpty(line) || bethFilesSet.Contains(line) ||
                    line[0] == '#' ||
                    line.TrimStart('*').StartsWith("blueprintships-", StringComparison.OrdinalIgnoreCase))
                    continue;

                progressBar1.Value++;
                modEnabled = line[0] == '*';
                pluginName = modEnabled ? line[1..] : line;

                // Initialize details.
                string description = string.Empty,
                       modFiles = string.Empty,
                       modVersion = string.Empty,
                       authorVersion = string.Empty,
                       aSafe = string.Empty,
                       modTimeStamp = string.Empty,
                       modID = string.Empty,
                       url = string.Empty;
                long modFileSize = 0;

                // Attempt a quick lookup.
                if (creationLookup.TryGetValue(pluginName, out int idx))
                {
                    description = CreationsTitle[idx];
                    rawVersion = CreationsVersion[idx];
                    versionDelimiter = rawVersion.IndexOf('.');
                    if (versionDelimiter > 0)
                    {
                        authorVersion = rawVersion[(versionDelimiter + 1)..];

                        try
                        {
                            if (versionDelimiter > 0 && versionDelimiter <= rawVersion.Length)
                            {
                                string timePart = rawVersion[..versionDelimiter];
                                if (double.TryParse(timePart, out double seconds))
                                {
                                    modVersion = start.AddSeconds(seconds).Date.ToString("yyyy-MM-dd");
                                    //modTimeStamp = Tools.ConvertTime(TimeStamp[idx]).ToString();
                                    if (DateTime.TryParse(modVersion, out var parsedModDate))
                                    {
                                        modVersion = parsedModDate.ToLongDateString();
                                    }
                                }
                                else // Handle failed parsing
                                    modVersion = "Invalid version format";
                            }
                            else // Handle unexpected delimiter position
                                modVersion = "Delimiter out of bounds";
                        }
                        catch (Exception ex) // Log or handle unexpected exceptions
                        {
                            //modVersion = $"Error: {ex.Message}";
                            modVersion = authorVersion;
                            LogError("Version number for " + description + ": " + ex.Message);
                        }
                    }
                    modFiles = CreationsFiles[idx];
                    aSafe = AchievementSafe[idx] ? "Yes" : "";
                    modTimeStamp = Tools.ConvertTime(TimeStamp[idx]).ToString();
                    if (DateTime.TryParse(modTimeStamp, out var parsedDate))
                    {
                        modTimeStamp = parsedDate.ToLongDateString();
                    }

                    modID = CreationsID[idx];
                    modFileSize = FileSize[idx] / 1024;
                    if (modEnabled)
                        totalFileSize += modFileSize;
                    url = $"https://creations.bethesda.net/en/{Tools.GameLibrary.GetById(Game).
                        CreationsSite}/details/{(modID.Length > 3 ? modID[webskipchars..] : modID)}/" +
                        CreationsTitle[idx].Replace(" ", "_").Replace("[", "_").Replace("]", "_").Replace("&", "_amp_").Replace("-", "_").Replace(".", "_");
                }
                else
                    description = "";

                // Buffer the row before adding.

                var row = new DataGridViewRow();
                row.CreateCells(dataGridView1); // Create cells based on current column structure

                // Update group information if available.
                if (!string.IsNullOrEmpty(LOOTPath) && Groups.groups != null && isGroupVisible)
                {
                    var group = Groups.plugins.FirstOrDefault(p => p.name.Equals(pluginName, StringComparison.OrdinalIgnoreCase));
                    if (group != null)
                    {
                        row.Cells[4].Value = group.group; // Group

                        // If a group URL exists, override URL and description.
                        if (group.url?.FirstOrDefault() is { } urlInfo)
                        {
                            url = urlInfo.link;
                            description = urlInfo.name;
                        }
                    }
                }

                // Process blocked mods.
                if (blockedMods.Contains(pluginName, StringComparer.OrdinalIgnoreCase))
                {
                    modEnabled = false;
                    row.Cells[13].Value = true; // Blocked column
                }

                enabledCount += modEnabled ? 1 : 0;

                /* Disabled for now.Interferes with group filter
                // Special handling for Bethesda Game Studio mods.
                if (pluginName.StartsWith("sfbgs", StringComparison.OrdinalIgnoreCase))
                {
                    string currentGroupX = row.Cells[4].Value?.ToString() ?? "Bethesda Game Studios Creations"; //Group = column 4
                    row.Cells[4].Value = $"{currentGroupX} (Bethesda)";
                }*/

                // Update required cells.
                row.Cells[1].Value = modEnabled; // Enabled = column 1
                row.Cells[2].Value = pluginName; // PluginName = column 2
                row.Cells[10].Value = modID; // CreationsID = column 10
                row.Cells[12].Value = url; // URL = column 12

                // Update additional columns if visible
                var columnUpdates = new Dictionary<int, (bool isVisible, object value)>
                {
                    [0] = (isIndexVisible, IndexCount++),
                    [3] = (isDescriptionVisible, description),
                    [5] = (isVersionVisible, modVersion),
                    [6] = (isAuthorVersionVisible, authorVersion),
                    [7] = (isTimeStampVisible, modTimeStamp),
                    [8] = (isAchievementsVisible, aSafe),
                    [9] = (isFilesVisible, modFiles),
                    [11] = (isFileSizeVisible, modFileSize != 0 ? modFileSize : null)
                };

                foreach (var kvp in columnUpdates)
                {
                    if (kvp.Value.isVisible)
                        row.Cells[kvp.Key].Value = kvp.Value.value;
                }

                if (!modEnabled && rowHighlight)
                    row.DefaultCellStyle.BackColor = rowColour;

                rowBuffer.Add(row);
            } // End of main loop

            dataGridView1.Rows.AddRange(rowBuffer.ToArray());

            // Restore column visibility based on user settings.
            SetColumnVisibility(Properties.Settings.Default.CreationsID, toolStripMenuCreationsID, dataGridView1.Columns["CreationsID"]);
            SetColumnVisibility(Properties.Settings.Default.URL, uRLToolStripMenuItem, dataGridView1.Columns["URL"]);

            if (ActiveOnly && dataGridView1.Rows.Count > 1000)
            {
                sbar("Too many rows to filter");
                ActiveOnly = Properties.Settings.Default.ActiveOnly = activeOnlyToolStripMenuItem.Checked = false;
            }

            if (ActiveOnly)
            {
                sbar("Hiding inactive mods...");
                statusStrip1.Refresh();
                foreach (DataGridViewRow row in dataGridView1.Rows)
                    if (!(bool)row.Cells["ModEnabled"].Value)
                        row.Visible = false;
            }

            progressBar1.Value = progressBar1.Maximum;
            progressBar1.Hide();

            dataGridView1.ResumeLayout(); // Resume layout
            dataGridView1.EndEdit();
            ResizeForm();

            // Process mod stats if the game path is set
            if (!string.IsNullOrEmpty(GamePath) && Properties.Settings.Default.ModStats)
            {
                sbar(ShowModStats(CreationsPlugin, enabledCount, totalFileSize));
            }
            else
                sbar("");
        }

        private bool InstallMod(string InstallMod = "")
        {
            string esmFile = "";
            string extractPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hstCMM");
            bool SFSEMod = false, looseFileMod = false;
            int filesInstalled = 0;

            if (!CheckGamePath()) // Bail out if game path not set
                return false;

            // Clean the extract directory if it exists.
            if (Directory.Exists(extractPath))
            {
                try { Directory.Delete(extractPath, true); }
                catch (Exception ex)
                {
                    LogError("Unable to clear extract directory " + ex.Message);
                }
            }

            // Obtain the mod file path either from the parameter or by showing a file dialog.
            string modFilePath = InstallMod;
            if (string.IsNullOrEmpty(modFilePath))
            {
                using (System.Windows.Forms.OpenFileDialog openMod = new System.Windows.Forms.OpenFileDialog
                {
                    InitialDirectory = Properties.Settings.Default.DownloadsDirectory,
                    Filter = "Archive Files (*.zip;*.7z;*.rar)|*.zip;*.7z;*.rar|All Files (*.*)|*.*",
                    Title = "Install Mod - Loose files partially supported"
                })
                {
                    if (openMod.ShowDialog() == DialogResult.OK)
                        modFilePath = openMod.FileName;
                }
            }

            if (string.IsNullOrEmpty(modFilePath))
                return false;

            string[] modFileTypes = { ".esp", ".esm", ".esl", ".ba2", ".bsa" }; // Install unzipped files directly

            if (modFileTypes.Contains(System.IO.Path.GetExtension(modFilePath), StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (File.Exists(System.IO.Path.Combine(GamePath, "Data", System.IO.Path.GetFileName(modFilePath))))
                    {
                        if (!NoWarn)
                            if (Tools.ConfirmAction($"Overwrite existing file {System.IO.Path.GetFileName(modFilePath)} in Data folder?",
                                "File exists", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                                return false;
                    }
                    File.Copy(modFilePath, System.IO.Path.Combine(GamePath, "Data", System.IO.Path.GetFileName(modFilePath)), true);
                    sbar2($"Copied {System.IO.Path.GetFileName(modFilePath)} to Data folder");
                    activityLog.WriteLog($"Copied {modFilePath} to {System.IO.Path.Combine(GamePath, "Data", System.IO.Path.GetFileName(modFilePath))}");
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                    MessageBox.Show(ex.Message);
                    return false;
                }
                if (modFilePath.Contains(".esm"))
                    UpdatePlugins();
                return true;
            }

            activityLog.WriteLog($"Starting mod install: {modFilePath}");
            // Show a loading screen while extracting.
            Form loadScreen = new frmLoading("Extracting mod...");
            loadScreen.Show();

            try
            {
                // Use ArchiveFile to extract mod content to temp folder
                string[] searchPatterns = { "*.7z", "*.rar", "*.zip" };

                using (ArchiveFile archiveFile = new ArchiveFile(modFilePath))
                {
                    sbar2($"Extracting: {modFilePath}");
                    statusStrip1.Refresh();
                    activityLog.WriteLog($"Extracting: {modFilePath}");
                    try
                    {
                        archiveFile.Extract(extractPath, password: txtSearchBox.Text);
                    }
                    catch (Exception ex)
                    {
                        LogError("Extraction failed: " + ex.Message);
                        MessageBox.Show("Extraction failed: " + ex.Message);
                        loadScreen.Close();
                        sbar("Extraction failed: " + ex.Message);
                        return false;
                    }

                    if (Directory.Exists(System.IO.Path.Combine(extractPath, "fomod")))
                    {
                        if (Tools.ConfirmAction("Attempt installation anyway?", "Fomod detected - mod will probably not install correctly",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Question) != DialogResult.Yes)
                        {
                            if (Directory.Exists(extractPath))
                                Directory.Delete(extractPath, true);
                            loadScreen.Close();
                            sbar("Install cancelled");
                            sbar2("");
                            return false;
                        }
                    }

                    // Check for embedded archive
                    if (Directory.Exists(extractPath))
                    {
                        foreach (string pattern in searchPatterns)
                        {
                            string[] archiveFiles = Directory.GetFiles(extractPath, pattern, System.IO.SearchOption.AllDirectories);

                            if (archiveFiles.Length > 0)
                            {
                                foreach (string file in archiveFiles)
                                {
                                    using ArchiveFile archiveFile2 = new ArchiveFile(file);
                                    sbar($"Extracting embedded archive: {file}");
                                    statusStrip1.Refresh();
                                    archiveFile2.Extract(extractPath);
                                    activityLog.WriteLog($"Extracting embedded archive: {file}");
                                }
                            }
                        }
                    }
                }

                // Update the downloads directory setting for future use.
                Properties.Settings.Default.DownloadsDirectory = System.IO.Path.GetDirectoryName(modFilePath);
                SaveSettings();
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show(ex.Message);
                loadScreen.Close();
                return false;
            }

            // Check what file types are in the arive
            if (Directory.EnumerateFiles(extractPath, "*.esm", System.IO.SearchOption.AllDirectories).Any())
                esmFile = Directory.GetFiles(extractPath, "*.esm", System.IO.SearchOption.AllDirectories).FirstOrDefault();
            if (Directory.EnumerateFiles(extractPath, "*.esp", System.IO.SearchOption.AllDirectories).Any())
                esmFile = Directory.GetFiles(extractPath, "*.esp", System.IO.SearchOption.AllDirectories).FirstOrDefault();
            if (Directory.EnumerateFiles(extractPath, "*.esl", System.IO.SearchOption.AllDirectories).Any())
                esmFile = Directory.GetFiles(extractPath, "*.esl", System.IO.SearchOption.AllDirectories).FirstOrDefault();
            if (Directory.EnumerateFiles(extractPath, "*.bk2", System.IO.SearchOption.AllDirectories).Any())
                activityLog.WriteLog("Warning: .bk2 files found in mod - these are not currently supported and will be ignored");

            // Move .esm and .ba2 files to the game's Data folder.
            try
            {
                filesInstalled += MoveExtractedFiles("*.esm", "esm");
                filesInstalled += MoveExtractedFiles("*.esp", "esp");
                filesInstalled += MoveExtractedFiles("*.ba2", "archive");
                filesInstalled += MoveExtractedFiles("*.bsa", "archive");
                filesInstalled += MoveExtractedFiles("*.esl", "esl");
            }
            catch (OperationCanceledException)
            {
                sbar("Mod installation cancelled by user");
                activityLog.WriteLog("Mod installation cancelled by user");
                return false;
            }

            // Install SFSE plugin if found.
            try
            {
                string[] sfseDirs = Directory.GetDirectories(extractPath, "SFSE", System.IO.SearchOption.AllDirectories);
                if (sfseDirs.Length > 0)
                    SFSEMod = true;

                foreach (string dir in sfseDirs)
                {
                    tempstr = System.IO.Path.Combine(GamePath, "Data", "SFSE");
                    tools.CopyDirectory(dir, tempstr);
                    activityLog.WriteLog($"Copied {dir} to {System.IO.Path.Combine(GamePath, "Data", System.IO.Path.GetFileName(tempstr))}");
                    filesInstalled++;
                }
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show($"An error occurred: {ex.Message}");
            }

            // Install SAF files if found.
            try
            {
                string[] SAFDirs = Directory.GetDirectories(extractPath, "SAF", System.IO.SearchOption.AllDirectories);
                foreach (string dir in SAFDirs)
                {
                    tempstr = System.IO.Path.Combine(GamePath, "Data", "SAF");
                    tools.CopyDirectory(dir, tempstr);
                    filesInstalled++;
                }
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show($"An error occurred: {ex.Message}");
            }

            // Install Loose files
            List<string> looseFileDirs = Tools.LooseFolderDirsOnly; // Get the list of loose file directories from the Tools class

            // Define the target directory
            var targetDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), System.IO.Path.Combine("My Games", GameName, "Data"));

            // Ensure the target directory exists
            Directory.CreateDirectory(targetDir);

            // Recursively search for each directory and copy its contents
            foreach (var dirName in looseFileDirs)
            {
                var directoriesFound = Directory.GetDirectories(extractPath, dirName, System.IO.SearchOption.AllDirectories);

                foreach (var sourceDir in directoriesFound)
                {
                    tools.CopyDirectory(sourceDir, System.IO.Path.Combine(targetDir, dirName));
                    activityLog.WriteLog($"Copying {sourceDir} to {System.IO.Path.Combine(targetDir, dirName)}");
                    filesInstalled++;
                }
                if (directoriesFound.Length > 0)
                    looseFileMod = true;
            }

            loadScreen.Close();

            // Clean up any temporary extraction files.
            if (Directory.Exists(extractPath))
                Directory.Delete(extractPath, true);

            // Display status messages based on what was installed.

            if (looseFileMod)
            {
                LooseFilesOnOff(true);
                sbar3($"Directories installed (loose files): {filesInstalled}");
                activityLog.WriteLog($"Directories installed (loose files): {filesInstalled}");
                if (Tools.ConfirmAction("Do you want to convert them", "Loose Files found", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    if (esmFile != "")
                        ConvertLooseFiles(System.IO.Path.GetFileNameWithoutExtension(esmFile));
                    else
                        ConvertLooseFiles();
                    sbar3("Converted loose files to archives");
                    if (returnStatus > 0)
                        activityLog.WriteLog("Converted loose files to archives");
                }
            }
            if (SFSEMod)
            {
                sbar2("SFSE mod installed");
                activityLog.WriteLog("SFSE mod installed");
            }

            if (filesInstalled > 0)
                UpdatePlugins();

            sbar2($"Files installed: {filesInstalled}");
            activityLog.WriteLog($"Mod files installed: {filesInstalled}");

            return true;

            // Helper local function that moves extracted files with confirmation if a destination file exists.
            int MoveExtractedFiles(string searchPattern, string fileTypeLabel)
            {
                int count = 0;
                foreach (string modFile in Directory.EnumerateFiles(extractPath, searchPattern, System.IO.SearchOption.AllDirectories))
                {
                    string fileName = System.IO.Path.GetFileName(modFile);
                    string destinationPath = System.IO.Path.Combine(GamePath, "Data", fileName);

                    if (File.Exists(destinationPath))
                    {
                        var dlg = Tools.ConfirmAction($"Overwrite {fileTypeLabel} {destinationPath}", "Replace mod?", MessageBoxButtons.YesNoCancel);
                        if (dlg == DialogResult.Yes)
                        {
                            File.Move(modFile, destinationPath, true);
                            activityLog.WriteLog($"Moving {modFile} to {destinationPath}");
                            count++;
                        }
                        if (dlg == DialogResult.Cancel)
                        {
                            loadScreen.Close();
                            throw new OperationCanceledException();
                        }
                        if (DialogResult == DialogResult.No)
                            break;
                        {
                            // If the user declines to overwrite, break out of this file loop
                            break;
                        }
                    }
                    else
                    {
                        File.Move(modFile, destinationPath, true);
                        activityLog.WriteLog($"Installing {modFile}");
                        count++;
                    }
                }
                return count;
            }
        }

        private object? JsonElementToType(System.Text.Json.JsonElement je, Type targetType)
        {
            try
            {
                if (targetType == typeof(string)) return je.GetString();
                if (targetType == typeof(bool)) return je.GetBoolean();
                if (targetType == typeof(int)) return je.GetInt32();
                if (targetType == typeof(long)) return je.GetInt64();
                if (targetType == typeof(double)) return je.GetDouble();
                if (targetType.IsEnum)
                {
                    var s = je.GetString();
                    if (s != null) return Enum.Parse(targetType, s);
                    return null;
                }

                // For complex types, try deserializing the element into the target type
                var raw = je.GetRawText();
                return System.Text.Json.JsonSerializer.Deserialize(raw, targetType);
            }
            catch
            {
                return null;
            }
        }

        private void KeyEvent(object sender, KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                /*case Keys.F5:
                    RefreshDataGrid();
                    break;*/

                case Keys.Escape:
                    txtSearchBox.Clear();
                    //txtSearchBox.Focus(); // Clear search box and focus it when Escape is pressed
                    dataGridView1.Focus();
                    break;
            }
            /*if (e.Control && e.KeyCode == Keys.F) // Ctrl+F to search
                txtSearchBox.Focus(); // Focus the search box when Ctrl+F is pressed*/
        }

        private void lightToolStripMenuItem_Click(object sender, EventArgs e)
        {
            lightToolStripMenuItem.Checked = !lightToolStripMenuItem.Checked;
            Properties.Settings.Default.DarkMode = 0;
            darkToolStripMenuItem.Checked = false;
            systemToolStripMenuItem.Checked = false;
            SetTheme();
            SetThemeMessage();
        }

        private void ToggleLogWindow()
        {
            if (logWindowToolStripMenuItem.Checked)
                SetupLogRow();
            else
                HideLogRow();
        }

        private void logWindowToolStripMenuItem_Click(object sender, EventArgs e)
        {
            logWindowToolStripMenuItem.Checked = !logWindowToolStripMenuItem.Checked;
            Properties.Settings.Default.LogWindow = logWindowToolStripMenuItem.Checked;
            ToggleLogWindow();
            if (logWindowToolStripMenuItem.Checked)
                ResizeForm();
        }

        private void looseFilesDisabledToolStripMenuItem_Click(object sender, EventArgs e)
        {
            LooseFiles = looseFilesDisabledToolStripMenuItem.Checked = !LooseFiles;
            LooseFilesOnOff(LooseFiles);
            Properties.Settings.Default.LooseFiles = LooseFiles;
        }

        private void LooseFilesMenuUpdate()
        {
            LooseFiles = looseFilesDisabledToolStripMenuItem.Checked = LooseFiles;
            Properties.Settings.Default.LooseFiles = LooseFiles;
        }

        private void LooseFilesOnOff(bool enable)
        {
            string filePath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "My Games", Tools.GameName, GameName + "Custom.ini");

            if (Tools.FileCompare(filePath, System.IO.Path.Combine(Tools.CommonFolder,
                GameName + "Custom.ini")) && enable == false) // Return if loose files are already disabled
                return;

            if (enable)
            {
                var existingLines = File.Exists(filePath) ? File.ReadLines(filePath).Select(line => line.Trim()).ToHashSet() : new HashSet<string>();

                string[] linesToAppend = { "[Archive]", "bInvalidateOlderFiles=1" };

                if (linesToAppend.Any(line => !existingLines.Contains(line)))
                {
                    File.AppendAllLines(filePath, linesToAppend.Where(line => !existingLines.Contains(line)));
                    LooseFiles = true;
                    sbar("Loose Files Enabled");
                    activityLog.WriteLog($"Loose files enabled in {GameName}Custom.ini");
                }
            }
            else if (File.Exists(filePath))
            {
                var updatedLines = File.ReadLines(filePath)
                    .Where(line => !new HashSet<string> { "[Archive]", "bInvalidateOlderFiles=1", "sResourceDataDirsFinal=" }.Contains(line.Trim()))
                    .ToList();

                File.WriteAllLines(filePath, updatedLines);
                LooseFiles = false;
                sbar("Loose Files Disabled");
                activityLog.WriteLog($"Loose files disabled in {GameName}Custom.ini");
            }
        }

        private void lOOTUserlistToolStripMenuItem_Click(object sender, EventArgs e)
        {
            BackupLOOTUserlist();
        }

        private void mnuBackupBlockedMods_Click(object sender, EventArgs e) // Backup BlockedMods.txt to a user selected folder
        {
            BackupBlockedMods();
        }

        private void mnuExportPDF_Click(object sender, EventArgs e)
        {
            var tableData = new List<List<string>>();
            var groupData = new List<string>(); // Store group information separately

            var visibleColumns = dataGridView1.Columns
                .Cast<DataGridViewColumn>()
                .Where(col => col.Visible && (!ActiveOnly || col.Name != "ModEnabled"))
                .ToList();

            // Find and remove the group column from visible columns
            var groupColumn = visibleColumns.FirstOrDefault(col => col.Name.ToLower().Contains("group") || col.HeaderText.ToLower().Contains("group"));
            if (groupColumn != null)
            {
                visibleColumns.Remove(groupColumn);
            }

            foreach (DataGridViewRow row in dataGridView1.Rows)
            {
                if (!row.IsNewRow && row.Visible)
                {
                    var rowData = new List<string>();

                    // Store group information
                    string groupValue = "";
                    if (groupColumn != null)
                    {
                        groupValue = row.Cells[groupColumn.Index].Value?.ToString() ?? "";
                    }
                    groupData.Add(groupValue);

                    foreach (var column in visibleColumns)
                    {
                        var cell = row.Cells[column.Index];
                        rowData.Add(cell.Value?.ToString() ?? "");
                    }

                    tableData.Add(rowData);
                }
            }

            // Group the data by group value while preserving order
            var groupedData = new Dictionary<string, List<List<string>>>();
            var groupOrder = new List<string>(); // Track the order of groups as they appear

            for (int i = 0; i < tableData.Count; i++)
            {
                string group = groupData[i];
                if (string.IsNullOrEmpty(group))
                    group = "Ungrouped";

                if (!groupedData.ContainsKey(group))
                {
                    groupedData[group] = new List<List<string>>();
                    groupOrder.Add(group); // Track the first occurrence of each group
                }

                groupedData[group].Add(tableData[i]);
            }

            var columnWidths = new List<int>();

            using (Graphics g = dataGridView1.CreateGraphics())
            {
                foreach (var column in visibleColumns)
                {
                    // Prefer DefaultCellStyle.Font or fallback to grid's font
                    var font = column.DefaultCellStyle.Font ?? dataGridView1.Font;
                    int maxWidth = TextRenderer.MeasureText(g, column.HeaderText ?? "", font).Width;

                    foreach (DataGridViewRow row in dataGridView1.Rows)
                    {
                        if (!row.IsNewRow && row.Visible)
                        {
                            string value = row.Cells[column.Index].Value?.ToString() ?? "";
                            int cellWidth = TextRenderer.MeasureText(g, value, font).Width;
                            maxWidth = Math.Max(maxWidth, cellWidth);
                        }
                    }

                    // Add padding and optionally clamp
                    columnWidths.Add(Math.Min(maxWidth + 12, 300)); // cap to 300pt max width
                }
            }

            // Generate PDF
            QuestPDF.Settings.License = LicenseType.Community;

            // Prompt for file name and path
            System.Windows.Forms.SaveFileDialog ExportActive = new()
            {
                Filter = "PDF File|*.pdf",
                Title = "Export to PDF",
                FileName = "Plugins.pdf",
            };

            DialogResult dlgResult = ExportActive.ShowDialog();
            if (dlgResult == DialogResult.OK)
            {
                Document.Create(container =>
                {
                    container.Page(page =>
                    {
                        page.MaxSize(PageSizes.A0.Landscape());
                        page.Size(PageSizes.A4.Landscape());
                        page.Margin(20);
                        page.DefaultTextStyle(x => x.FontSize(12).FontColor(Colors.Black));

                        page.Footer().AlignLeft().Text(text =>
                        {
                            text.Span($"Exported on {DateTime.Now:yyyy-MM-dd}").FontSize(8).FontColor(Colors.Grey.Darken1);
                            text.Span(" - Page ").FontSize(8).FontColor(Colors.Grey.Darken1);
                            text.CurrentPageNumber().FontSize(8).FontColor(Colors.Grey.Darken1);
                            text.Span(" of ").FontSize(8).FontColor(Colors.Grey.Darken1);
                            text.TotalPages().FontSize(8).FontColor(Colors.Grey.Darken1);
                        });

                        page.Content().Column(col =>
                        {
                            // Main title on first page
                            col.Item().Text($"Mod List Export {cmbProfile.Text}").FontSize(28).Bold().FontColor(Colors.Blue.Darken2).AlignCenter();
                            col.Item().PaddingBottom(20);

                            // Define single color per group
                            var groupColors = new[]
                            {
                        Colors.Blue.Darken2,      // Professional navy
                        Colors.Green.Darken2,     // Forest green
                        Colors.Purple.Darken2,    // Deep purple
                        Colors.Orange.Darken2,    // Burnt orange
                        Colors.Red.Darken2,       // Dark red
                        Colors.Teal.Darken2,      // Dark teal
                        Colors.Brown.Darken2,     // Dark brown
                        Colors.Indigo.Darken2     // Deep indigo
                    };

                            // Create one continuous table with all data
                            col.Item().Table(table =>
                            {
                                // Define columns
                                table.ColumnsDefinition(columns =>
                                {
                                    foreach (var width in columnWidths)
                                    {
                                        //columns.ConstantColumn(width);
                                        columns.RelativeColumn(1);
                                    }
                                });

                                // Header row that will repeat on each page
                                table.Header(header =>
                                {
                                    foreach (DataGridViewColumn column in visibleColumns)
                                    {
                                        header.Cell().Element(c => c.Background(Colors.Grey.Lighten3)
                                            .BorderBottom(2)
                                            .BorderColor(Colors.Blue.Darken2)
                                            .PaddingVertical(8)
                                            .PaddingHorizontal(8))
                                            .Text(text => text.Span(column.HeaderText).Bold().FontColor(Colors.Blue.Darken2));
                                    }
                                });

                                // Data rows for all groups - iterate in original order
                                int colorIndex = 0;
                                foreach (var groupName in groupOrder)
                                {
                                    var groupColor = groupColors[colorIndex % groupColors.Length];
                                    colorIndex++;

                                    // Group subheading row - single color background with white text
                                    table.Cell().ColumnSpan((uint)visibleColumns.Count)
                                        .Element(c => c.Background(groupColor)
                                            .PaddingVertical(10)
                                            .PaddingHorizontal(12))
                                        .Text(text => text.Span(groupName).FontSize(12).Bold().FontColor(Colors.White));

                                    // Data rows for this group - black text on white background
                                    foreach (var row in groupedData[groupName])
                                    {
                                        foreach (var cell in row)
                                        {
                                            table.Cell().Element(CellStyle).Text(text => text.Span(cell).FontColor(Colors.Black));
                                        }
                                    }
                                }

                                // Styling helper for data cells - clean white background with subtle borders
                                static IContainer CellStyle(IContainer container) => container
                                    .Background(Colors.White)
                                    .Padding(8)
                                    //.BorderBottom(1)
                                    .BorderColor(Colors.Grey.Lighten1);
                            });
                        });
                    });
                }).GeneratePdf(ExportActive.FileName);
            }

            // Open the PDF if the user confirms
            if (Tools.ConfirmAction("Open PDF", "Open the exported file", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                Tools.OpenFile(ExportActive.FileName);
        }

        private void mnuRestoreBlockedMods_Click(object sender, EventArgs e) // Restore BlockedMods.txt from backup folder
        {
            using FolderBrowserDialog folderBrowserDialog = new();
            folderBrowserDialog.Description = "Choose folder to restore BlockedMods.txt from";
            folderBrowserDialog.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); // Set initial directory to Documents Directory
            if (folderBrowserDialog.ShowDialog() == DialogResult.OK)
            {
                string selectedFolderPath = folderBrowserDialog.SelectedPath;

                string backupFilePath = System.IO.Path.Combine(selectedFolderPath, "BlockedMods.txt");
                string destinationPath = System.IO.Path.Combine(Tools.LocalAppDataPath, "BlockedMods.txt");

                if (!File.Exists(backupFilePath))
                {
                    MessageBox.Show("BlockedMods.txt not found in the selected folder.");
                    return;
                }

                try
                {
                    File.Copy(backupFilePath, destinationPath, true);
                    RefreshDataGrid();
                    sbar("BlockedMods.txt restored successfully.");
                    activityLog.WriteLog($"BlockedMods.txt restored from {selectedFolderPath}");
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                    MessageBox.Show($"An error occurred while restoring BlockedMods.txt: {ex.Message}", "Restore Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void mO2ToolStripMenuItem_Click(object sender, EventArgs e)
        {
            string MO2Path = Properties.Settings.Default.MO2Path;
            if (MO2Path != "")
            {
                try
                {
                    var result = Process.Start(MO2Path);
                    if (result != null)
                    {
                        SaveSettings();
                        if (frmLoadOrder.log)
                            activityLog.WriteLog("Starting Mod Organizer 2");
                        System.Windows.Forms.Application.Exit();
                    }
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                    MessageBox.Show(ex.Message);
                }
            }
            else
                MessageBox.Show("MO2 doesn't seem to be installed or path not configured.");
        }

        private void modBackupsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!string.IsNullOrEmpty(Properties.Settings.Default.BackupDirectory))
                Tools.OpenDirectory(Properties.Settings.Default.BackupDirectory);
            else
                MessageBox.Show("Backup directory will be set after backing up a mod", "Backup Directory Not Set",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void modContentsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            string modName;

            if (dataGridView1.CurrentRow is null || dataGridView1.CurrentRow.IsNewRow)
            {
                MessageBox.Show("Please select a mod first.");
                return;
            }

            var selectedRows = dataGridView1.SelectedRows.Cast<DataGridViewRow>().ToList();

            foreach (DataGridViewRow row in selectedRows)
            {
                modName = row.Cells["PluginName"].Value.ToString();

                frmModContents fmc = new(modName);
                fmc.Show();
            }
        }

        private void ToggleModStats()
        {
            modStatsToolStripMenuItem.Checked = !modStatsToolStripMenuItem.Checked;
            Properties.Settings.Default.ModStats = modStatsToolStripMenuItem.Checked;
            if (modStatsToolStripMenuItem.Checked)
                RefreshDataGrid();
        }

        private void modStatsToolStripMenuItem_Click(object sender, EventArgs e) // Toggle Mod Stats visibility
        {
            ToggleModStats();
        }

        private void MoveBottom()
        {
            if (ActiveOnly)
                ActiveOnlyToggle();
            int rowIndex = dataGridView1.SelectedCells[0].RowIndex;
            int colIndex = 1;
            DataGridViewRow selectedRow = dataGridView1.Rows[rowIndex];

            dataGridView1.Rows.Remove(selectedRow);
            dataGridView1.Rows.Insert(dataGridView1.Rows.Count, selectedRow);
            dataGridView1.ClearSelection();
            dataGridView1.Rows[^1].Cells[colIndex].Selected = true;
            int lastRowIndex = dataGridView1.Rows.Count - 1; // Get the index of the last row

            if (lastRowIndex >= 0) // Ensure the DataGridView has rows
            {
                dataGridView1.FirstDisplayedScrollingRowIndex = lastRowIndex; // Scroll to the last row
            }
            activityLog.WriteLog($"Moved {selectedRow.Cells["PluginName"].Value} to bottom of list");
            isModified = true;
        }

        private void MoveDown()
        {
            int rowIndex = dataGridView1.SelectedCells[0].OwningRow.Index;
            int colIndex = 1;

            if (rowIndex == dataGridView1.Rows.Count - 1)
                return; // Already at the bottom

            if (ActiveOnly)
                ActiveOnlyToggle();

            DataGridViewRow selectedRow = dataGridView1.Rows[rowIndex];
            dataGridView1.Rows.Remove(selectedRow);
            dataGridView1.Rows.Insert(rowIndex + 1, selectedRow);
            dataGridView1.ClearSelection();
            dataGridView1.Rows[rowIndex + 1].Selected = true;
            dataGridView1.Rows[rowIndex + 1].Cells[colIndex].Selected = true;
            activityLog.WriteLog($"Moved {selectedRow.Cells["PluginName"].Value} down the list from {selectedRow.Index} to {selectedRow.Index + 1}");
            isModified = true;
        }

        private void MoveTop()
        {
            if (ActiveOnly)
                ActiveOnlyToggle();
            int rowIndex = dataGridView1.SelectedCells[0].RowIndex;
            DataGridViewRow selectedRow = dataGridView1.Rows[rowIndex];
            int colIndex = 1;

            dataGridView1.Rows.Remove(selectedRow);
            dataGridView1.Rows.Insert(0, selectedRow);
            dataGridView1.ClearSelection();
            dataGridView1.Rows[0].Cells[colIndex].Selected = true;
            if (dataGridView1.Rows.Count > 0) // Ensure the DataGridView has rows
            {
                dataGridView1.FirstDisplayedScrollingRowIndex = 0; // Scroll to the first row
            }
            activityLog.WriteLog($"Moved {selectedRow.Cells["PluginName"].Value} to top of list");
            isModified = true;
        }

        private void moveUnusedModsOutOfDataDirectoryToolStripMenuItem_Click(object sender, EventArgs e)
        {
            List<string> mods = new(), modsToMove = new();
            int moveCount = 0;

            frmMoveMods moveModsForm = new();
            moveModsForm.ShowDialog();
            if (returnStatus == 0) // 0 = Cancel, 1 = Creations, 2 = Other, 3 = Both
            {
                sbar("Move Inactive Mods cancelled.");
                return;
            }

            foreach (DataGridViewRow row in dataGridView1.Rows)
            {
                if ((bool)row.Cells["ModEnabled"].Value == false) // Disabled only
                {
                    switch (returnStatus)
                    {
                        case 1: // Creations
                            if (!string.IsNullOrEmpty(row.Cells["CreationsID"].Value.ToString()))
                                modsToMove.Add(row.Cells["PluginName"].Value.ToString());
                            break;

                        case 2: // Other
                            if (string.IsNullOrEmpty(row.Cells["CreationsID"].Value.ToString()))
                                modsToMove.Add(row.Cells["PluginName"].Value.ToString());
                            break;

                        case 3: // Both
                            modsToMove.Add(row.Cells["PluginName"].Value.ToString());
                            break;

                        case 4: // Blocked mods
                            if (row.Cells["Blocked"].Value != null && (bool)row.Cells["Blocked"].Value == true)
                                modsToMove.Add(row.Cells["PluginName"].Value.ToString());
                            break;
                    }
                }
                else
                    mods.Add(row.Cells["PluginName"].Value.ToString());
            }

            if (modsToMove.Count == 0)
            {
                sbar("No inactive mods found to move.");
                MessageBox.Show("No inactive mods found to move.", "Move Inactive Mods", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            foreach (var dontRemove in tools.BethFiles)
            {
                modsToMove.RemoveAll(m => m.StartsWith(dontRemove, StringComparison.OrdinalIgnoreCase));
            }

            frmGenericTextList inactive = new("These mods will be moved", modsToMove); // Show list of mods to be moved
            inactive.ShowDialog();
            if (returnStatus == 0)
            {
                sbar("Move Inactive Mods cancelled.");
                activityLog.WriteLog("Move Inactive Mods cancelled by user.");
                return;
            }
            if (Tools.ConfirmAction("Move Inactive Mods\nExisting files will not be moved", $"Move {modsToMove.Count} inactive mods to a separate folder?",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            using FolderBrowserDialog folderBrowserDialog = new();
            folderBrowserDialog.Description = "Select destination folder for inactive mods";
            folderBrowserDialog.ShowDialog();
            if (string.IsNullOrEmpty(folderBrowserDialog.SelectedPath))
                return;
            string destDir = System.IO.Path.Combine(folderBrowserDialog.SelectedPath, "Inactive Mods");
            foreach (var mod in modsToMove)
            {
                string[] patterns = { mod[..mod.LastIndexOf('.')] + ".*", mod[..mod.LastIndexOf('.')] + " - *.ba2" }; // Strip extension
                foreach (var pattern in patterns)
                {
                    var files = Directory.GetFiles(System.IO.Path.Combine(GamePath, "Data"), pattern);
                    foreach (var file in files)
                    {
                        if (!Directory.Exists(destDir))
                            Directory.CreateDirectory(destDir);
                        string destPath = System.IO.Path.Combine(destDir, System.IO.Path.GetFileName(file));
                        try
                        {
                            sbar($"Moving {System.IO.Path.GetFileName(file)}...");
                            statusStrip1.Refresh();
                            if (!File.Exists(destPath))
                            {
                                File.Move(file, destPath);
                                activityLog.WriteLog($"Moved inactive mod file {System.IO.Path.GetFileName(file)} to Inactive Mods folder.");
                                moveCount++;
                            }
                            else
                                activityLog.WriteLog($"Skipped {System.IO.Path.GetFileName(file)}. File exists.");
                        }
                        catch (Exception ex)
                        {
                            LogError(ex.Message);
                            sbar($"Failed to move {System.IO.Path.GetFileName(file)}:\n{ex.Message}");
                        }
                    }
                }
            }
            if (moveCount > 0)
            {
                sbar($"Inactive mods moved to {destDir}");
                activityLog.WriteLog($"Moved {moveCount} inactive mod files to {destDir}");
                MessageBox.Show("Press the Update button to refresh the mod list or Cancel to leave the Plugins.txt file unchanged.");
            }
            else
                activityLog.WriteLog("No files were moved. All destination files already exist.");
        }

        private void MoveUp()
        {
            int rowIndex = dataGridView1.SelectedCells[0].OwningRow.Index;
            int colIndex = 1;

            if (rowIndex == 0)
                return; // Already at the top

            if (ActiveOnly)
                ActiveOnlyToggle();

            DataGridViewRow selectedRow = dataGridView1.Rows[rowIndex];
            dataGridView1.Rows.Remove(selectedRow);
            dataGridView1.Rows.Insert(rowIndex - 1, selectedRow);
            dataGridView1.ClearSelection();
            dataGridView1.Rows[rowIndex - 1].Selected = true;
            dataGridView1.Rows[rowIndex - 1].Cells[colIndex].Selected = true;
            activityLog.WriteLog($"Moved {selectedRow.Cells["PluginName"].Value} up the list from {selectedRow.Index + 2} to {selectedRow.Index + 1}");
            isModified = true;
        }

        private void nexusTrackingToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.OpenUrl($"https://www.nexusmods.com/{GameName.ToLower()}/mods/trackingcentre?tab=tracked+content+updates");
        }

        private void nexusUpdatedModsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.OpenUrl($"https://www.nexusmods.com/games/{GameName}/mods?sort=updatedAt");
        }

        private void openAllActiveModWebPagesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            int i;
            string url;

            if (Tools.ConfirmAction("Are you sure you want to open all mod web pages?", "This might take a while and a lot of memory",
                MessageBoxButtons.YesNo) == DialogResult.Yes)
            {
                for (i = 0; i < dataGridView1.RowCount; i++)
                {
                    url = (string)dataGridView1.Rows[i].Cells["URL"].Value;
                    if ((bool)dataGridView1.Rows[i].Cells["ModEnabled"].Value == true && url != "")
                        Tools.OpenUrl(url);
                }
            }
        }

        private void openToolStripMenuItem_Click(object sender, EventArgs e)
        {
            string profileFolder = System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName)
                                   ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

            System.Windows.Forms.OpenFileDialog openPlugins = new()
            {
                InitialDirectory = profileFolder,
                Filter = "Txt File|*.txt",
                Title = "Load Profile"
            };

            if (openPlugins.ShowDialog() == DialogResult.OK && !string.IsNullOrEmpty(openPlugins.FileName))
            {
                if (Profiles)
                {
                    Properties.Settings.Default.ProfileFolder = System.IO.Path.GetDirectoryName(openPlugins.FileName).Replace(GameName, "") ?? profileFolder;
                    SwitchProfile(openPlugins.FileName);
                    GetProfiles();
                    SaveSettings();
                }
                else
                {
                    SwitchProfile(openPlugins.FileName);
                }
            }
        }

        private void CreationsUpdateStart()
        {
            if (!Properties.Settings.Default.CreationsUpdate) // Catalog Auto Restore off etc.
            {
                cretionsUpdateToolStripMenuItem.Checked = true;
                Properties.Settings.Default.CreationsUpdate = true;
                Properties.Settings.Default.AutoRestore = false;
                Properties.Settings.Default.AutoCheck = true;

                if (Tools.ConfirmAction("1. Start the game and update Creations mods.\n2. Don't Load a Save Game\n3. Quit the game and run this app again\n\n" +
                    "To Cancel this option," +
                    " click this menu option again\n\nRun the game now?", "Steps to Update Creations Mods", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    true) == DialogResult.Yes)
                {
                    activityLog.WriteLog("Creations Update started, running game now");
                    RunGame(); ;
                }
            }
            else
            {
                cretionsUpdateToolStripMenuItem.Checked = false; // Cancel Creations update
                Properties.Settings.Default.CreationsUpdate = false;
                Properties.Settings.Default.AutoRestore = true;
                MessageBox.Show("Catalog Auto Restore set to on", "Creations Update Cancelled",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                activityLog.WriteLog("Creations Update Cancelled");
            }
        }

        private void prepareForCreationsUpdateToolStripMenuItem_Click(object sender, EventArgs e) // Workaround for Creations update re-downloading mods
        {
            CreationsUpdateStart();
        }

        private void profileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            try
            {
                Tools.OpenDirectory(Properties.Settings.Default.ProfileFolder);
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show("Error opening profile folder: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void programOptionsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            openFileDialog1.Title = "Select the program to run";
            if (!string.IsNullOrEmpty(Properties.Settings.Default.RunProgramPath))
            {
                openFileDialog1.InitialDirectory = System.IO.Path.GetDirectoryName(Properties.Settings.Default.RunProgramPath);
                openFileDialog1.FileName = System.IO.Path.GetFileName(Properties.Settings.Default.RunProgramPath);
            }
            openFileDialog1.ShowDialog();
            if (!string.IsNullOrEmpty(openFileDialog1.FileName))
                Properties.Settings.Default.RunProgramPath = openFileDialog1.FileName;
        }

        private void readfilePathToolStripMenuItem_Click(object sender, EventArgs e)
        {
            System.Windows.Forms.OpenFileDialog openReadfile = new()
            {
                InitialDirectory = Properties.Settings.Default.ReadfilePath,
                Filter = "Exe Files|*.exe",
                Title = "Locate readfile.exe"
            };

            if (openReadfile.ShowDialog() == DialogResult.OK && !string.IsNullOrEmpty(openReadfile.FileName))
            {
                Properties.Settings.Default.ReadfilePath = openReadfile.FileName;
                SaveSettings();
                sbar("Readfile path set to: " + openReadfile.FileName);
                activityLog.WriteLog("Readfile path set to: " + openReadfile.FileName);
            }
        }

        private void ReadLOOTGroups() // Read LOOT Groups
        {
            string yamlPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                $"LOOT\\games\\{GameName}\\userlist.yaml");
            if (!File.Exists(yamlPath))
                return;
            try
            {
                //var deserializer = new DeserializerBuilder().Build();
                var deserializer = new DeserializerBuilder()
                    .WithNamingConvention(UnderscoredNamingConvention.Instance)
                    .IgnoreUnmatchedProperties()
                    .Build();

                string yamlContent = File.ReadAllText(yamlPath);
                Groups = deserializer.Deserialize<Tools.Configuration>(yamlContent);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"LOOT userlist.yaml possibly corrupt\nPossible missing display field in required mods\nRun LOOT to edit metadata\n{ex.InnerException?.Message}",
                    "Yaml decoding error", MessageBoxButtons.OK, MessageBoxIcon.Stop);
                LogError(ex.InnerException?.Message);
            }
        }

        private void RefreshDataGrid()
        {
            if (isModified && Tools.ConfirmAction("Save Changes?", "Load order has been modified", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                SavePlugins();
            if (!Profiles)
                InitDataGrid();

            GetProfiles();
            GridSorted = false;
            isModified = false;
            GameVersionDisplay();
            toolStripStatusStats.ForeColor = DefaultForeColor;
            activityLog.WriteLog("Refresh complete");
            sbar3("Refresh complete");
            sbar4("");
        }

        private void refreshToolStripMenuItem_Click(object sender, EventArgs e)
        {
            RefreshDataGrid();
        }

        private int RemoveDuplicates()
        {
            string loText = System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt");
            if (!File.Exists(loText)) return 0;

            var plugins = new HashSet<string>(
                File.ReadLines(loText)
                    .Where(line => !string.IsNullOrEmpty(line) && line[0] != '#') // Remove comments
            );

            int originalCount = dataGridView1.RowCount;
            if (originalCount != plugins.Count)
            {
                File.WriteAllLines(loText, plugins);
                InitDataGrid();
                isModified = true;
                SavePlugins();
            }

            int removedCount = originalCount - dataGridView1.RowCount;
            activityLog.WriteLog($"Duplicates Removed: {removedCount}");
            sbar4($"Duplicates removed: {removedCount}");
            return removedCount;
        }

        private void removeDuplicatesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            RemoveDuplicates();
        }

        private int RemoveMissing() // Remove missing .esm/.esp entries from Plugins.txt
        {
            int removedFiles = 0;

            if (!CheckGamePath() || string.IsNullOrEmpty(GamePath))
                return 0; // Can't proceed without game path

            string directory = System.IO.Path.Combine(GamePath, "Data");
            List<string> pluginFiles = tools.GetPluginList(Game); // Get existing plugin files

            try
            {
                pluginFiles.AddRange(Directory.EnumerateFiles(directory, "*.esp", System.IO.SearchOption.TopDirectoryOnly)
                                              .Select(System.IO.Path.GetFileName));
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show($"Error reading plugin files: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 0;
            }

            var existingPlugins = new HashSet<string>(
                dataGridView1.Rows.Cast<DataGridViewRow>()
                                 .Select(row => row.Cells["PluginName"].Value?.ToString())
                                 .Where(value => !string.IsNullOrEmpty(value))
            );

            var filesToRemove = existingPlugins.Except(pluginFiles)
                                               .Union(tools.BethFiles) // Preserve Union here to remove both missing and base game files
                                               .ToList();

            foreach (var fileToRemove in filesToRemove)
            {
                var rowsToRemove = dataGridView1.Rows.Cast<DataGridViewRow>()
                                                    .Where(row => row.Cells["PluginName"].Value?.ToString() == fileToRemove)
                                                    .ToList();

                foreach (var row in rowsToRemove)
                {
                    activityLog.WriteLog($"Removing {fileToRemove} from Plugins.txt");
                    dataGridView1.Rows.Remove(row);
                    removedFiles++;
                }
            }

            if (removedFiles > 0)
            {
                isModified = true;
                SavePlugins(); // Save changes to Plugins.txt
            }

            sbar4($"Plugins removed: {removedFiles}");
            activityLog.WriteLog($"Plugins removed: {removedFiles}");

            return removedFiles;
        }

        private void removeMissingModsFromBlockedModstxtToolStripMenuItem_Click(object sender, EventArgs e)
        {
            var blockedMods = Tools.BlockedMods();
            var missingMods = pluginList.Intersect(blockedMods);

            try
            {
                if (File.Exists(System.IO.Path.Combine(Tools.LocalAppDataPath, "BlockedMods.txt")))
                {
                    File.WriteAllLines(System.IO.Path.Combine(Tools.LocalAppDataPath, "BlockedMods.txt"), missingMods);
                    sbar3("Removed missing mods from BlockedMods.txt");
                    activityLog.WriteLog("Removed missing mods from BlockedMods.txt");
                }
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show("Error writing BlockedMods.txt: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void removeSFSEToolStripMenuItem_Click(object sender, EventArgs e)
        {
            string[] files = Directory.GetFiles(GamePath, "sfse_*.dll", System.IO.SearchOption.TopDirectoryOnly); // Delete the dll files as well
            foreach (var file in files)
            {
                if (File.Exists(file))
                {
                    activityLog.WriteLog("Deleting " + tempstr);
                    tools.DeleteFileToBin(file);
                }
                else
                    activityLog.WriteLog($"{tempstr} not found");
            }

            tempstr = System.IO.Path.Combine(GamePath, "sfse_loader.exe");
            if (File.Exists(tempstr))
            {
                activityLog.WriteLog("Deleting " + tempstr);
                tools.DeleteFileToBin(tempstr);
            }
            else
                activityLog.WriteLog($"{tempstr} not found");
        }

        private void renameModToolStripMenuItem_Click(object sender, EventArgs e)
        {
            List<string> files = new();
            if (!CheckGamePath()) // Abort if game path not set
                return;

            if (Tools.ConfirmAction("This may affect other mods.", "Rename mod - Use with caution", MessageBoxButtons.YesNo,
                MessageBoxIcon.Exclamation) != DialogResult.Yes)
                return;

            string directoryPath = System.IO.Path.Combine(GamePath, "Data");
            var row = dataGridView1.CurrentRow;
            string ModName = row.Cells["PluginName"].Value.ToString();
            ModName = ModName[..ModName.LastIndexOf('.')]; // Strip extension
            string ModFile = System.IO.Path.Combine(directoryPath, ModName);

            // Collect existing mod-related files
            string[] fixedExtensions = { ".esp", ".esm", " - voices_en.ba2" };
            foreach (var ext in fixedExtensions)
            {
                string fullPath = ModFile + ext;
                if (File.Exists(fullPath))
                    files.Add(fullPath);
            }

            // Handle texture files like " - textures*.ba2"
            string pattern = ModName + " - textures*.ba2";

            string[] matchedFiles = Directory.GetFiles(directoryPath, System.IO.Path.GetFileName(pattern));
            files.AddRange(matchedFiles);

            // Handle texture files like " - main*.ba2"
            pattern = ModName + " - main*.ba2";
            matchedFiles = Directory.GetFiles(directoryPath, System.IO.Path.GetFileName(pattern));
            files.AddRange(matchedFiles);

            string userInput = Interaction.InputBox("New Name:", $"Rename Mod {ModName}");
            if (string.IsNullOrWhiteSpace(userInput))
                return;
            userInput = System.IO.Path.GetFileNameWithoutExtension(userInput); // Remove any extension from user input

            // Rename each file
            foreach (var oldPath in files)
            {
                string extensionPart = oldPath.Substring(ModFile.Length); // Get suffix like ".esp" or " - textures01.ba2"
                string newPath = System.IO.Path.Combine(directoryPath, userInput + extensionPart);

                try
                {
                    File.Move(oldPath, newPath);
                    activityLog.WriteLog($"Renamed: {System.IO.Path.GetFileName(oldPath)} to {System.IO.Path.GetFileName(newPath)}");
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                    MessageBox.Show($"Failed to rename {oldPath} to {newPath}:\n{ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }

            SyncPlugins();
            sbar($"Mod {ModName} renamed to: {userInput}");
        }

        private void resetAppPreferencesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ResetPreferences();
        }

        private int ResetDefaults()
        {
            string LooseFilesDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "My Games", GameName), // Check if loose files are enabled
        filePath = System.IO.Path.Combine(LooseFilesDir, $"{GameName}Custom.ini");
            int ChangeCount = 0;

            if (File.Exists(filePath)) // Disable loose files
            {
                ChangeCount += UndoVortexChanges(false);

                var lines = File.ReadAllLines(filePath).ToList();
                if (lines.Contains("bInvalidateOlderFiles=1"))
                {
                    LooseFilesOnOff(false);
                    ChangeCount++;
                }

                if (Delccc()) // Delete ccc
                    ChangeCount++;

                if (ResetGameCustomINI(false) == 1) // Apply recommended settings
                    ChangeCount++;

                sbar3(ChangeCount.ToString() + " Change(s) made to ini files");
            }
            sbar5("Auto Reset");
            return ChangeCount;
        }

        private void ResetEverything(bool silent = false)
        {
            int actionCount;

            if (!silent)
                if (Tools.ConfirmAction("This will reset all game settings and delete all loose files folders", "Are you sure?", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Exclamation) == DialogResult.No)
                    return;
            activityLog.WriteLog("Starting reset everything.");
            //actionCount = Restore [GameName]INI();
            actionCount = DeleteLooseFileFolders();
            actionCount += ResetDefaults();
            actionCount += CheckArchives();

            sbar3(actionCount.ToString() + " Change(s) made");
            activityLog.WriteLog("Reset everything: " + actionCount.ToString() + " Change(s) made");
        }

        private void resetEverythingToolStripMenuItem_Click(object sender, EventArgs e) // Reset all game settings and delete loose file folders, preserves app settings.
        {
            ResetEverything();
        }

        private int ResetGameCustomINI(bool ConfirmOverwrite)  // true for confirmation
        {
            if (ConfirmOverwrite)
            {
                DialogResult DialogResult = MessageBox.Show($"This will overwrite your {GameName}Custom.ini to a recommended version", "Are you sure?",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Stop);
                if (DialogResult != DialogResult.Yes)
                    return 0;
            }

            try
            {
                if (!Tools.FileCompare(System.IO.Path.Combine(Tools.CommonFolder, $"{GameName}Custom.ini"),
                    System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "My Games", GameName, $"{GameName}Custom.ini"))) // Check if game Custom.ini needs resetting
                {
                    File.Copy(System.IO.Path.Combine(Tools.CommonFolder, $"{GameName}Custom.ini"),
                        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                        "My Games", GameName, $"{GameName}Custom.ini"), true);
                    sbar3($"{GameName}Custom.ini restored");
                    activityLog.WriteLog($"{GameName} Custom.ini restored");
                    return 1;
                }
                else
                {
                    return 0;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, $"Error restoring {GameName}Custom.ini");
                LogError("Unable to reset INI " + ex.Message);
                return 0;
            }
        }

        private void ResetLoadScreen()
        {
            Properties.Settings.Default.LoadScreenFilename = "";
            Properties.Settings.Default.RandomLoadScreen = randomToolStripMenuItem.Checked = false;
            Properties.Settings.Default.LoadScreenSequence = sequenceToolStripMenuItem.Checked = false;
            Properties.Settings.Default.LoadScreenIndex = 0;
            SaveSettings();
        }

        private void resetLoadScreenToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ResetLoadScreen();
        }

        private void resetToVanillaGameSettingsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (Tools.ConfirmAction("Reset ini settings?", "Reset to recommended settings", MessageBoxButtons.YesNo) == DialogResult.Yes)
                ResetDefaults();
        }

        private void ResetWindowSize()
        {
            System.Drawing.Rectangle resolution = Screen.PrimaryScreen.Bounds; // Resize window to 85% of screen width
            double screenWidth = resolution.Width;
            double screenHeight = resolution.Height;
            this.Width = (int)(screenWidth * 0.85);
            this.Height = (int)(screenHeight * 0.85);
            this.StartPosition = FormStartPosition.CenterScreen;
            activityLog.WriteLog("Window size reset to default");
        }

        private void ResizeForm()
        {
            if (!resizeToolStripMenuItem.Checked)
                return;

            // Force autosize calculation
            dataGridView1.AutoResizeColumns();
            dataGridView1.AutoResizeRows();

            // Calculate total width of visible columns
            int totalWidth = 0;
            foreach (DataGridViewColumn col in dataGridView1.Columns)
            {
                if (col.Visible)
                    totalWidth += col.Width;
            }

            // Calculate total height of visible rows
            int totalHeight = dataGridView1.ColumnHeadersHeight;
            foreach (DataGridViewRow row in dataGridView1.Rows)
            {
                if (row.Visible)
                    totalHeight += row.Height;
            }
            totalHeight += dataGridView1.Margin.All * 30;

            // Add padding for borders, scrollbars, margins
            totalWidth += SystemInformation.VerticalScrollBarWidth + dataGridView1.RowHeadersWidth +
                SystemInformation.BorderSize.Width * 2 + dataGridView1.Margin.All * 2;

            // Desired size
            int desiredWidth = totalWidth + 50;
            if (desiredWidth < flowLayoutPanel1.Width + 50)
                desiredWidth = flowLayoutPanel1.Width + 50;
            int desiredHeight = totalHeight + menuStrip1.Height + flowLayoutPanel1.Height +
                statusStrip1.Height + SystemInformation.CaptionHeight + SystemInformation.BorderSize.Height;
            if (toolStrip1.Visible)
                desiredHeight += toolStrip1.Height;
            if (rtbLog.Visible)
                desiredHeight += rtbLog.Height;

            // Clamp to screen working area
            System.Drawing.Rectangle screenBounds = Screen.FromControl(this).WorkingArea;
            int finalWidth = Math.Min(desiredWidth, screenBounds.Width);
            int finalHeight = Math.Min(desiredHeight, screenBounds.Height);
            finalHeight = Math.Max(finalHeight, 600); // Minimum height

            // Apply size
            this.Size = new System.Drawing.Size(finalWidth, finalHeight);

            // Center form
            int x = (screenBounds.Width - this.Width) / 2 + screenBounds.Left;
            int y = (screenBounds.Height - this.Height) / 2 + screenBounds.Top;

            this.Location = new Point(x, y);
        }

        private void resizeToolStripMenuItem_Click(object sender, EventArgs e)
        {
            resizeToolStripMenuItem.Checked = Properties.Settings.Default.Resize = !resizeToolStripMenuItem.Checked;
            ResizeForm();
        }

        private void RestoreAppSettings()
        {
            using var ofd = new System.Windows.Forms.OpenFileDialog
            {
                Title = "Import application settings from JSON",
                Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
                DefaultExt = "json",
                Multiselect = false
            };

            if (ofd.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                var json = File.ReadAllText(ofd.FileName);
                Dictionary<string, object> dict = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object?>>(json);
                if (dict is null) throw new InvalidOperationException("Invalid JSON or empty file.");
                ApplySettings(dict);
                Properties.Settings.Default.Save();
                tools.RestartApp("App settings restored");
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show(this, "Import failed: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void restoreContentCatalogtxtToolStripMenuItem_Click(object sender, EventArgs e)
        {
            using FolderBrowserDialog folderBrowserDialog = new();
            folderBrowserDialog.Description = "Choose folder to restore ContentCatalog.txt from";
            folderBrowserDialog.InitialDirectory =
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); // Set initial directory to Documents Directory
            if (folderBrowserDialog.ShowDialog() == DialogResult.OK)
            {
                string selectedFolderPath = folderBrowserDialog.SelectedPath;

                string backupFilePath = System.IO.Path.Combine(selectedFolderPath, "ContentCatalog.txt");
                string destinationPath = System.IO.Path.Combine(Tools.GameAppData, "ContentCatalog.txt");

                if (!File.Exists(backupFilePath))
                {
                    MessageBox.Show("ContentCatalog.txt not found in the selected folder.");
                    return;
                }

                try
                {
                    File.Copy(backupFilePath, destinationPath, true);
                    RefreshDataGrid();
                    sbar("ContentCatalog.txt restored successfully.");
                    activityLog.WriteLog($"ContentCatalog.txt restored from {selectedFolderPath}");
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                    MessageBox.Show($"An error occurred while restoring ContentCatalog.txt: {ex.Message}", "Restore Failed",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void RestorePlugins()
        {
            string sourceFileName = System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt.bak");
            string destFileName = System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt");

            try
            {
                // Copy the file
                File.Copy(sourceFileName, destFileName, true); // overwrite
                InitDataGrid();

                toolStripStatusStats.ForeColor = DefaultForeColor;
                SavePlugins();
                sbar("Restore done");
                activityLog.WriteLog($"Restore of {System.IO.Path.GetFileName(sourceFileName)} done to {System.IO.Path.GetFileName(destFileName)}");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error: {ex.Message}", "Restore failed");
                LogError("Restore failed " + ex.Message);
            }
        }

        private void restoreProfilesToolStripMenuItem_Click(object sender, EventArgs e) // Restore profiles from Backup folder
        {
            if (Properties.Settings.Default.ProfileFolder == "" ||
                !Directory.Exists(System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName, "Backup")))
            {
                MessageBox.Show("No profile or backup folder set");
                return;
            }

            if (Tools.ConfirmAction("Restore Profile Backup", "Restore Backup", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.No)
            {
                sbar("Restore cancelled");
                return;
            }

            if (Directory.Exists(System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName, "Backup")))
            {
                foreach (var item in Directory.EnumerateFiles(System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName, "Backup"), "*.txt",
                    System.IO.SearchOption.TopDirectoryOnly))
                {
                    string fileName = System.IO.Path.GetFileName(item);
                    string destinationPath = System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName, fileName);
                    File.Copy(item, destinationPath, true);
                    activityLog.WriteLog($"Restored {item} from backup folder {destinationPath}.");
                }
                sbar("Profiles restored from Backup folder");
                RefreshDataGrid();
            }
            else
            {
                sbar("No backup folder found");
            }
        }

        private int RestoreGameINI()
        {
            string iniPath = System.IO.Path.Combine(GamePath, $"{GameName}.ini");

            if (!Tools.FileCompare(iniPath, System.IO.Path.Combine(Tools.CommonFolder, $"{GameName}.ini")))
            {
                try
                {
                    File.Copy(System.IO.Path.Combine(Tools.CommonFolder, $"{GameName}.ini"), System.IO.Path.Combine(GamePath, $"{GameName}.ini"), true); // Restore game.ini
                    sbar3($"{GameName}.ini restored");
                    activityLog.WriteLog($"{GameName}.ini restored to default settings");
                    return 1;
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                    MessageBox.Show(ex.Message);
                    return 0;
                }
            }
            else
            {
                sbar3($"{GameName}.ini Matches Default");
                activityLog.WriteLog($"{GameName}.ini Matches Default");
                return 0;
            }
        }

        private void restoreGameiniToolStripMenuItem_Click(object sender, EventArgs e)
        {
            RestoreGameINI();
        }

        private void rtbLog_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
                contextMenuLogRow.Show(Cursor.Position);
        }

        private void runBatchFileToolStripMenuItem_Click(object sender, EventArgs e)
        {
            tempstr = "\"" + Properties.Settings.Default.ReadFileBatchPath + "\"";

            if (!string.IsNullOrEmpty(tempstr))
                //Task.Run(() => Tools.OpenFile(Path.Combine(Properties.Settings.Default.ReadfilePath,Properties.Settings.Default.ReadFileBatchPath)));

                Process.Start(new ProcessStartInfo
                {
                    FileName = tempstr,
                    WorkingDirectory = Properties.Settings.Default.ReadFileBatchPath,
                    UseShellExecute = true
                });
            else
                MessageBox.Show("Batch file path not set. Please set it in the settings.", "Batch File Not Set", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void RunGame()
        {
            bool result;

            tempstr = Properties.Settings.Default.RunProgramPath;
            if (Properties.Settings.Default.RunProgram && !string.IsNullOrEmpty(tempstr))
            {
                if (File.Exists(tempstr))
                {
                    if (Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(tempstr)).Length == 0)
                        Process.Start(tempstr); // Start the configured program before running the game.
                }
                else
                {
                    if (Tools.ConfirmAction($"Run program path not found: {tempstr}", "Stop Game Launch?", MessageBoxButtons.YesNo,
                        MessageBoxIcon.Error) == DialogResult.Yes)
                        return;
                }
            }

            Properties.Settings.Default.GameVersion = GameVersion;
            SaveSettings();
            Form SS;
            /*if (devMode)
                SS = new frmSplashScreenVideo();
            else*/
            SS = new frmSplashScreen();

            sbar("Starting game...");
            if (GameVersion != MS && Properties.Settings.Default.LoadScreenEnabled)
                SS.Show();

            if (isModified)
                SavePlugins();
            activityLog.WriteLog($"Starting game: {GameName}");
            result = Tools.StartGame(GameVersion);
            activityLog.WriteLog($"Game started: {GameVersion}, Status: {result}");

            if (!result) // Stop timer and close load screen if game failed to start
            {
                timer1.Stop();
                SS.Close();
            }
            else
            {
                if (Properties.Settings.Default.LoadScreenEnabled)
                    timer1.Start();
                else
                    this.Close();
            }
        }

        private int RunLOOT(bool LOOTMode) // True for autosort
        {
            string GameFolder = Tools.GameLibrary.GetById(Game).AppData;
            bool profilesActive = Profiles;
            string lootPath = Properties.Settings.Default.LOOTPath;
            int sortResult = 0;

            if (isModified) SavePlugins();
            if (LOOTMode && pluginList.Any(x => x.EndsWith(".esp", StringComparison.OrdinalIgnoreCase)))
            {
                LogError("Sort aborted - .esp found");
                return 0;
            }

            // Try detecting LOOT if installed in default location
            if (string.IsNullOrEmpty(lootPath) && File.Exists(@"C:\Program Files\LOOT\LOOT.exe"))
            {
                lootPath = @"C:\Program Files\LOOT\LOOT.exe";
                Properties.Settings.Default.LOOTPath = lootPath;
                SaveSettings();
            }

            // Prompt for LOOT path if not found
            if (string.IsNullOrEmpty(lootPath) && !SetLOOTPath())
            {
                sbar("LOOT path is required to run LOOT");
                return 0;
            }

            ResetGroupsButton();
            string cmdLine = (GameVersion != MS) ? $"--game=\"{GameFolder}\"" : $"--game=\"{GameFolder} (MS Store)\"";
            if (LOOTMode) cmdLine += " --auto-sort";

            // Store current Plugins.txt
            var currentPlugins = File.ReadAllText(System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt"));

            // Temporarily disable profiles
            Profiles = cmbProfile.Enabled = chkProfile.Checked = false;

            // Start LOOT process and wait for it to close
            ProcessStartInfo startInfo = new()
            {
                FileName = lootPath,
                Arguments = cmdLine,
                WorkingDirectory = System.IO.Path.GetDirectoryName(lootPath) ?? string.Empty
            };

            activityLog.WriteLog($"Starting LOOT with arguments: {cmdLine}");
            using (Process process = Process.Start(startInfo))
            {
                process.WaitForExit();
                /*int returnCode = process.ExitCode;
                activityLog.WriteLog($"LOOT exited with code: {returnCode}");*/
                ReadLOOTGroups();
            }

            if (Properties.Settings.Default.AutoDelccc)
                Delccc();
            InitDataGrid();

            // Remove base game files and blueprintships- files if LOOT added them
            tools.BethFiles.ForEach(bethFile =>
            {
                var rowToRemove = dataGridView1.Rows
                    .Cast<DataGridViewRow>()
                    .FirstOrDefault(row => row.Cells["PluginName"].Value as string == bethFile ||
                        row.Cells["PluginName"].Value.ToString().Contains("blueprintships-", StringComparison.OrdinalIgnoreCase));

                if (rowToRemove != null) dataGridView1.Rows.Remove(rowToRemove);
            });

            var newPlugins = File.ReadAllText(System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt")); // Get new plugin list after LOOT changes
            if (!currentPlugins.SequenceEqual(newPlugins))
            {
                tempstr = "LOOT sorting complete";
                activityLog.WriteLog(tempstr);
                sbar(tempstr);
                sortResult = 1;
                isModified = true;
            }
            else
            {
                tempstr = "LOOT did not change plugin order";
                activityLog.WriteLog(tempstr);
                sbar(tempstr);
            }

            // Re-enable profiles if previously active
            Profiles = profilesActive;
            cmbProfile.Enabled = Profiles;
            chkProfile.Checked = Profiles;
            if (isModified)
                SavePlugins();
            return sortResult;
        }

        private void runProgramToolStripMenuItem_Click(object sender, EventArgs e)
        {
            runProgramToolStripMenuItem.Checked = Properties.Settings.Default.RunProgram = !runProgramToolStripMenuItem.Checked;
            SaveSettings();
        }

        private void saveAsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!Directory.Exists(System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName)))
            {
                if (Tools.ConfirmAction($"{GameName} Directory does not exist. Create it?", "Create Directory?",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    Directory.CreateDirectory(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "hst Mod Manager", GameName));
                    Properties.Settings.Default.ProfileFolder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "hst Mod Manager");
                }
            }

            System.Windows.Forms.SaveFileDialog saveDialog = new()
            {
                InitialDirectory = System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName) ??
                                   Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                Filter = "Txt File|*.txt",
                Title = "Save Profile As"
            };

            if (saveDialog.ShowDialog() != DialogResult.OK || string.IsNullOrEmpty(saveDialog.FileName))
                return;

            isModified = true;
            SaveLO(saveDialog.FileName);
            SaveProfileSettings(saveDialog.FileName);
        }

        private void savedGameToolStripMenuItem_Click(object sender, EventArgs e)
        {
            string savesPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", GameName, "Saves");
            if (Directory.Exists(savesPath))
                Tools.OpenDirectory(savesPath);
            else
                MessageBox.Show("Save game directory not found.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private void SaveLO(string PluginFileName)
        {
            if (GridSorted)
            {
                MessageBox.Show("Save disabled");
                return;
            }

            List<string> blockedMods = Tools.BlockedMods();
            try
            {
                using (StreamWriter writer = new(PluginFileName))
                {
                    writer.WriteLine($"# This file is used by {GameName} to keep track of your downloaded content.");
                    writer.WriteLine("# Please do not modify this file.");

                    foreach (DataGridViewRow row in dataGridView1.Rows)
                    {
                        var pluginName = row.Cells["PluginName"].Value as string;
                        if (string.IsNullOrEmpty(pluginName))
                            continue;

                        // Disable mod if it exists in BlockedMods
                        bool modEnabled = row.Cells["ModEnabled"].Value as bool? ?? false;
                        modEnabled &= !blockedMods.Contains(pluginName);

                        writer.Write(modEnabled ? "*" : "");
                        writer.WriteLine(pluginName);
                    }
                }
                pluginList = tools.GetPluginList(Game);
            }
            catch (Exception ex)
            {
                FileInfo fileInfo = new FileInfo(PluginFileName);

                if (fileInfo.Exists)
                {
                    bool isReadOnly = fileInfo.IsReadOnly;
                    MessageBox.Show($"{PluginFileName} is read-only", "Unable to save plugins", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                else
                {
                    LogError($"Error saving {System.IO.Path.GetFileName(PluginFileName)}: {ex.Message}");
                }
            }

            sbar2($"{System.IO.Path.GetFileName(PluginFileName)} saved");
            isModified = false;
            activityLog.WriteLog($"{System.IO.Path.GetFileName(PluginFileName)} saved");
        }

        private void saveOnExitToolStripMenuItem_Click(object sender, EventArgs e)
        {
            saveOnExitToolStripMenuItem.Checked = Properties.Settings.Default.SaveLog = !saveOnExitToolStripMenuItem.Checked;
        }

        private void SavePlugins()
        {
            string pluginPath = System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt");
            SaveLO(pluginPath);

            if (Profiles && !string.IsNullOrEmpty(cmbProfile.Text))
            {
                string profilePath = System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName, cmbProfile.Text);

                if (!Tools.FileCompare(pluginPath, profilePath))
                {
                    SaveLO(profilePath); // Save profile if updated
                    toolStripStatus2.Text += $", {cmbProfile.Text} profile saved";
                }
            }
        }

        private void SaveProfileSettings(string fileName)
        {
            Properties.Settings.Default.ProfileFolder = System.IO.Path.GetDirectoryName(fileName).Replace(GameName, "");
            SaveSettings();
            SwitchProfile(fileName);
            GetProfiles();
            isModified = false;
        }

        private void saveToolStripMenuItem_Click(object sender, EventArgs e)
        {
            SavePlugins();
        }

        private void SaveWindowSettings()
        {
            Properties.Settings.Default.WindowLocation = this.Location; // Save window pos and size
            Properties.Settings.Default.WindowSize = this.Size;
        }

        private void sbar(string StatusBarMessage)
        {
            toolStripStatusStats.Text = StatusBarMessage;
        }

        private void sbar2(string StatusBarMessage)
        {
            toolStripStatus2.Text = StatusBarMessage;
        }

        private void sbar3(string StatusBarMessage)
        {
            toolStripStatus3.Text = StatusBarMessage;
        }

        private void sbar4(string StatusBarMessage)
        {
            toolStripStatus4.Text = StatusBarMessage;
        }

        private void sbar5(string StatusMessage)
        {
            toolStripStatusTime.Text = StatusMessage;
        }

        private void scriptLogsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            tempstr = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", GameName, "Logs\\Script");
            if (!Directory.Exists(tempstr))
            {
                MessageBox.Show("Script logs directory not found.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            Tools.OpenDirectory(tempstr);
        }

        private void FindMod()
        {
            // Exit if the search box is empty.
            if (string.IsNullOrEmpty(txtSearchBox.Text))
                return;

            if (!chkFindFiltered.Checked && ActiveOnly)
                ActiveOnlyToggle();

            // Lowercase the search query for case-insensitive matching.
            string searchQuery = txtSearchBox.Text.ToLowerInvariant();

            int currentIndex;
            if (dataGridView1.Rows.GetRowCount(DataGridViewElementStates.Visible) == 0) // Return if no visible rows
                return;
            try
            {
                currentIndex = dataGridView1.CurrentCell.RowIndex;
            }
            catch
            {
                dataGridView1.Focus();
                currentIndex = dataGridView1.CurrentCell.RowIndex;
            }
            int totalRows = dataGridView1.RowCount;

            // Loop through all rows starting after the current one, then wrap around.
            for (int offset = 1; offset <= totalRows; offset++)
            {
                int rowIndex = (currentIndex + offset) % totalRows;
                var cellValue = dataGridView1.Rows[rowIndex].Cells["PluginName"].Value;
                var cellDescription = dataGridView1.Rows[rowIndex].Cells["Description"].Value;
                string cellText = cellValue?.ToString().ToLowerInvariant() ?? string.Empty;
                string cellDescriptionText = cellDescription?.ToString().ToLowerInvariant() ?? string.Empty;

                if ((cellText.Contains(searchQuery) || cellDescriptionText.Contains(searchQuery)) &&
                    dataGridView1.Rows[rowIndex].Cells["PluginName"].Visible)
                {
                    // Report the result.
                    string foundText = cellValue?.ToString() ?? "";
                    sbar($"Found {txtSearchBox.Text} in {foundText}");
                    // Set current cell
                    dataGridView1.CurrentCell = dataGridView1.Rows[rowIndex].Cells["PluginName"];
                    return;
                }
            }

            // Notify that the search query was not found.
            sbar($"{txtSearchBox.Text} not found");
        }

        private void setDirectoryToolStripMenuItem_Click(object sender, EventArgs e)
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Select a directory for the log file";
                dialog.UseDescriptionForTitle = true;
                dialog.InitialDirectory = Properties.Settings.Default.LogFileDirectory;
                DialogResult result = dialog.ShowDialog();

                if (result != DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
                    return;

                Properties.Settings.Default.LogFileDirectory = dialog.SelectedPath;
                SaveSettings();
                EnableLog();
            }
        }

        private bool SetLOOTPath()
        {
            openFileDialog1.InitialDirectory = Properties.Settings.Default.LOOTPath;
            openFileDialog1.Filter = "Executable Files|*.exe";
            openFileDialog1.Title = "Set the path to the LOOT executable";
            openFileDialog1.FileName = "LOOT.exe";

            if (openFileDialog1.ShowDialog() == DialogResult.OK && !string.IsNullOrEmpty(openFileDialog1.FileName))
            {
                Properties.Settings.Default.LOOTPath = openFileDialog1.FileName;
                SaveSettings();
                MessageBox.Show($"LOOT path set to {openFileDialog1.FileName}", "Restart the app for changes to take effect");
                return true;
            }
            return false;
        }

        private void SetTheme()
        {
            // Set the color mode based on the theme
            var colorMode = Properties.Settings.Default.DarkMode switch
            {
                0 => SystemColorMode.Classic,
                1 => SystemColorMode.Dark,
                2 => SystemColorMode.System,
                _ => SystemColorMode.Classic // Default fallback
            };

            try
            {
                System.Windows.Forms.Application.SetColorMode(colorMode);
            }
            catch (Exception ex)
            {
                LogError("SetTheme error: " + ex.Message);
            }

            // Update menu item selection
            var menuItems = new Dictionary<int, ToolStripMenuItem>
            {
                 { 0, lightToolStripMenuItem },
                 { 1, darkToolStripMenuItem },
                 { 2, systemToolStripMenuItem }
             };
            if (menuItems.TryGetValue(Properties.Settings.Default.DarkMode, out var menuItem))
                menuItem.Checked = true;

            // Apply UI changes for dark mode conditions
            if (colorMode == SystemColorMode.Dark ||
               (colorMode == SystemColorMode.System && System.Windows.Forms.Application.SystemColorMode == SystemColorMode.Dark))
            {
                dataGridView1.EnableHeadersVisualStyles = false;
                dataGridView1.DefaultCellStyle.SelectionBackColor = System.Drawing.Color.Blue; // Background color of selected cells
                dataGridView1.DefaultCellStyle.SelectionForeColor = System.Drawing.Color.White; // Text color of selected cells
                statusStrip1.BackColor = System.Drawing.Color.Black;
            }
            else
                dataGridView1.EnableHeadersVisualStyles = true;
        }

        private void SetThemeMessage()
        {
            if (Tools.ConfirmAction("Restart for all changes to be applied", "App restart recommended", MessageBoxButtons.YesNo,
                MessageBoxIcon.Information) == DialogResult.Yes)
                tools.RestartApp("Theme change");
        }

        private void SetupColumns()
        {
            var props = Properties.Settings.Default;
            SetColumnVisibility(props.TimeStamp, timeStampToolStripMenuItem, dataGridView1.Columns["TimeStamp"]);
            SetColumnVisibility(props.Achievements, toolStripMenuAchievements, dataGridView1.Columns["Achievements"]);
            SetColumnVisibility(props.CreationsID, toolStripMenuCreationsID, dataGridView1.Columns["CreationsID"]);
            SetColumnVisibility(props.Files, toolStripMenuFiles, dataGridView1.Columns["Files"]);
            SetColumnVisibility(props.Group, toolStripMenuGroup, dataGridView1.Columns["Group"]);
            SetColumnVisibility(props.Index, toolStripMenuIndex, dataGridView1.Columns["Index"]);
            SetColumnVisibility(props.FileSize, toolStripMenuFileSize, dataGridView1.Columns["FileSize"]);
            SetColumnVisibility(props.URL, uRLToolStripMenuItem, dataGridView1.Columns["URL"]);
            SetColumnVisibility(props.Version, toolStripMenuVersion, dataGridView1.Columns["Version"]);
            SetColumnVisibility(props.AuthorVersion, toolStripMenuAuthorVersion, dataGridView1.Columns["AuthorVersion"]);
            SetColumnVisibility(props.Description, toolStripMenuDescription, dataGridView1.Columns["Description"]);
            SetColumnVisibility(props.Blocked, blockedToolStripMenuItem, dataGridView1.Columns["Blocked"]);
            SetColumnVisibility(props.LastModified, lastModifiedToolStripMenuItem, dataGridView1.Columns["LastModified"]);
        }

        private void SetupGame()
        {
            GameVersion = Properties.Settings.Default.GameVersion;
            Game = Properties.Settings.Default.Game;

            //GameName = gl.GameName(Properties.Settings.Default.Game);
            var x = Properties.Settings.Default.Game;
            GameName = Tools.GameLibrary.GetById(Game).GameName;
            activityLog.WriteLog($"Game set to {GameName}");
            GameExists = Tools.CheckGame(); // Check if game appdata folder exists

            string PluginsPath = System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt");
            if (!File.Exists(PluginsPath) && GameExists)
            {
                MessageBox.Show(@"Missing Plugins.txt file

Click Ok to create a blank Plugins.txt file
Click File->Restore if you have a backup of your Plugins.txt file
Alternatively, run the game once to have it create a Plugins.txt file for you.
The game will delete your Plugins.txt file if it doesn't find any mods", "Plugins.txt not found");

                try
                {
                    File.WriteAllText(PluginsPath, $"# This file is used by {GameName} to keep track of your downloaded content.\n# Please do not modify this file.\n");
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                }
            }

            // Do a 1-time backup of Plugins.txt if it doesn't exist
            try
            {
                if (!File.Exists(System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt.bak")) && File.Exists(PluginsPath))
                {
                    File.Copy(PluginsPath, Tools.GameAppData + @"\Plugins.txt.bak");
                    sbar2("Plugins.txt backed up to Plugins.txt.bak");
                }
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
            }

            // Setup game version
            if (GameVersion != MS)
            {
                GamePath = Properties.Settings.Default.GamePath;
                if (GamePath == "")
                {
                    GamePath = tools.GetSteamGamePath(GameName); // Detect Steam path
                    if (GamePath == "")
                    {
                        GamePath = tools.SetGamePath();
                        Properties.Settings.Default.GamePath = GamePath;
                    }
                }
            }
            else
            {
                if (Properties.Settings.Default.GamePathMS == "")
                    tools.SetGamePathMS();
                GamePath = Properties.Settings.Default.GamePathMS;
            }
            if (!Tools.CheckGame())
                GamePath = "";

            if (Properties.Settings.Default.AutoDelccc)
            {
                toolStripMenuAutoDelccc.Checked = true;
                if (Delccc())
                    sbar("CCC deleted");
            }

            switch (GameVersion)
            {
                case Steam:
                    toolStripMenuSteam.Checked = true;
                    break;

                case MS:
                    toolStripMenuMS.Checked = true;
                    break;

                case Custom:
                    toolStripMenuCustom.Checked = true;
                    break;

                case SFSE:
                    gameVersionSFSEToolStripMenuItem.Checked = true;
                    break;
            }
        }

        private void SetupLogRow()
        {
            if (!Properties.Settings.Default.LogWindow)
                return;

            tableLayoutPanel1.RowStyles[2].SizeType = SizeType.Percent; // Set datagrid display height
            tableLayoutPanel1.RowStyles[2].Height = 85f;
            tableLayoutPanel1.RowStyles[3].SizeType = SizeType.Percent; // Set log display height
            tableLayoutPanel1.RowStyles[3].Height = 15f;
            rtbLog.Visible = true;
            rtbLog.Dock = DockStyle.Fill;
            ResizeForm();
        }

        private void SetUpMenus()
        {
            menuStrip1.Font = Properties.Settings.Default.FontSize; // Set custom font size
            this.Font = Properties.Settings.Default.FontSize;

            var settings = Properties.Settings.Default;
            // Assign values
            toggleToolStripMenuItem.Checked = settings.Log;
            toolStripMenuProfilesOn.Checked = settings.ProfileOn;
            compareProfilesToolStripMenuItem.Checked = settings.CompareProfiles;
            looseFilesDisabledToolStripMenuItem.Checked = LooseFiles || settings.LooseFiles;
            autoSortToolStripMenuItem.Checked = AutoSort = settings.AutoSort;
            activeOnlyToolStripMenuItem.Checked = ActiveOnly = settings.ActiveOnly;
            autoUpdateModsToolStripMenuItem.Checked = AutoUpdate = settings.AutoUpdate;
            toolStripMenuAutoDelccc.Checked = settings.AutoDelccc;
            autoResetToolStripMenuItem.Checked = settings.AutoReset;
            showTimeToolStripMenuItem.Checked = timer2.Enabled = settings.Showtime;
            activateNewModsToolStripMenuItem.Checked = settings.ActivateNew;
            disableAllWarningToolStripMenuItem.Checked = NoWarn = settings.NoWarn;
            toolStripMenuLOOTToggle.Checked = settings.LOOTEnabled;
            cretionsUpdateToolStripMenuItem.Checked = settings.CreationsUpdate;
            modStatsToolStripMenuItem.Checked = settings.ModStats;
            blockedToolStripMenuItem.Checked = settings.Blocked;
            blockedModsToolStripMenuItem.Checked = settings.BlockedView;
            if (Properties.Settings.Default.VortexPath != "")
                vortexToolStripMenuItem.Visible = true;
            runProgramToolStripMenuItem.Checked = settings.RunProgram;
            resizeToolStripMenuItem.Checked = settings.Resize;
            enableSplashScreenToolStripMenuItem.Checked = Properties.Settings.Default.LoadScreenEnabled;
            logWindowToolStripMenuItem.Checked = Properties.Settings.Default.LogWindow;
            saveOnExitToolStripMenuItem.Checked = Properties.Settings.Default.SaveLog;
            rowHighlightToolStripMenuItem.Checked = Properties.Settings.Default.RowHighlight;
            randomToolStripMenuItem.Checked = Properties.Settings.Default.RandomLoadScreen;
            sequenceToolStripMenuItem.Checked = Properties.Settings.Default.LoadScreenSequence;
            chkFindFiltered.Checked = Properties.Settings.Default.FindActiveOnly;
            statusStrip1.Visible = statusStripToolStripMenuItem.Checked = Properties.Settings.Default.StatusStrip;
            compactViewToolStripMenuItem.Checked = Properties.Settings.Default.CompactView;
            if (compactViewToolStripMenuItem.Checked)
                CompactView();
            buttonsToolStripMenuItem.Checked = Properties.Settings.Default.Buttons;
            if (!buttonsToolStripMenuItem.Checked)
                ToggleButtons(false);

            showToolStripToolStripMenuItem.Checked = Properties.Settings.Default.ToolBar;
            if (showToolStripToolStripMenuItem.Checked)
                toolStrip1.Visible = true;
            /*fullScreenToolStripMenuItem.Checked = Properties.Settings.Default.FullScreen;
            if (fullScreenToolStripMenuItem.Checked)
                FullScreen();*/
        }

        private void sFSEPluginsToolStripMenuItem_Click(object sender, EventArgs e) // Open SFSE Plugins Directory
        {
            string SFSEPlugins = System.IO.Path.Combine(GamePath, @"Data\SFSE\Plugins");
            if (Directory.Exists(SFSEPlugins))
                Tools.OpenDirectory(SFSEPlugins);
            else
                MessageBox.Show("Unable to find SFSE Plugins Directory");
        }

        private void showAllToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ShowHideColumns(true);
        }

        private void ShowHideColumns(bool action)
        {
            {
                var items = new[]
           {
    ("TimeStamp", timeStampToolStripMenuItem),
    ("Achievements", toolStripMenuAchievements),
    ("CreationsID", toolStripMenuCreationsID),
    ("Files", toolStripMenuFiles),
    ("Group", toolStripMenuGroup),
    ("Index", toolStripMenuIndex),
    ("FileSize", toolStripMenuFileSize),
    ("URL", uRLToolStripMenuItem),
    ("Version", toolStripMenuVersion),
    ("AuthorVersion", toolStripMenuAuthorVersion),
    ("Description", toolStripMenuDescription),
    ("Blocked", blockedToolStripMenuItem),
    ("LastModified",lastModifiedToolStripMenuItem)
};

                foreach (var (columnName, menuItem) in items)
                {
                    SetColumnVisibility(action, menuItem, dataGridView1.Columns[columnName]);
                    Properties.Settings.Default[columnName] = action;
                }
            }
        }

        private void ShowLog() // Show Activity Log
        {
            tempstr = Properties.Settings.Default.LogFileDirectory;
            if (tempstr == "")
                tempstr = Tools.LocalAppDataPath;
            string pathToFile = System.IO.Path.Combine(tempstr, "Activity Log.txt");
            if (File.Exists(pathToFile))
                Process.Start("explorer", pathToFile);
            else
                sbar3("Activity Log not found.");
        }

        private string ShowModStats(List<string> CreationsPlugin, int enabledCount, double totalFileSize)
        {
            string loText = System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt"), StatText = "",
                GameFolder = Tools.GameLibrary.GetById(Game).AppData; ;
            int ba2Count, esmCount, espCount, mainCount;
            var dataDirectory = System.IO.Path.Combine(GamePath, "Data");
            try
            {
                // Cache file paths and load BGS archives
                var bgsArchives = File.ReadLines(System.IO.Path.Combine(Tools.CommonFolder,
                    Tools.GameLibrary.GetById(Game).ExcludeFile + " Archives.txt"))
                    .Where(line => line.Length > 4)
                    .Select(line => line[..^4].ToLowerInvariant())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                // Load enabled plugins
                var enabledPlugins = File.ReadLines(loText)
                    .Where(line => line.StartsWith('*') && line.Length > 1)
                    .Select(line => line[1..])
                    .Where(plugin => plugin.Contains('.'))
                    .Select(plugin => plugin.Split('.')[0].ToLowerInvariant())
                    .Where(plugin => !bgsArchives.Contains(plugin))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                // Process all BA2 files
                var allBa2Files = Directory.EnumerateFiles(dataDirectory, "*.ba2", System.IO.SearchOption.TopDirectoryOnly);
                var archives = new List<string>();
                var mainArchivePlugins = new List<string>();
                var textureArchivePlugins = new List<string>();

                foreach (var file in allBa2Files)
                {
                    var fileNameWithoutExt = System.IO.Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrEmpty(fileNameWithoutExt))
                        continue;

                    var lowerFileName = fileNameWithoutExt.ToLowerInvariant();

                    // Skip BGS archives
                    if (bgsArchives.Contains(lowerFileName))
                        continue;

                    archives.Add(lowerFileName);

                    // Check for main archives and extract mod name
                    if (lowerFileName.Contains(" - main", StringComparison.OrdinalIgnoreCase))
                    {
                        var modName = lowerFileName.Replace(" - main", string.Empty, StringComparison.OrdinalIgnoreCase);
                        mainArchivePlugins.Add(modName);
                    }

                    // Check for texture archives and extract mod name
                    if (lowerFileName.Contains(" - textures", StringComparison.OrdinalIgnoreCase))
                    {
                        var modName = lowerFileName.Replace(" - textures", string.Empty, StringComparison.OrdinalIgnoreCase);
                        textureArchivePlugins.Add(modName);
                    }
                }

                // Calculate all counts
                ba2Count = Directory.EnumerateFiles(dataDirectory, "*.ba2", System.IO.SearchOption.TopDirectoryOnly).Count();
                esmCount = Directory.EnumerateFiles(dataDirectory, "*.esm", System.IO.SearchOption.TopDirectoryOnly).Count();

                espCount = Directory.EnumerateFiles(dataDirectory, "*.esp", System.IO.SearchOption.TopDirectoryOnly)
                    .Select(file => System.IO.Path.GetFileNameWithoutExtension(file))
                    .Where(plugin => !string.IsNullOrEmpty(plugin))
                    .Count(plugin => enabledPlugins.Contains(plugin.ToLowerInvariant()));

                mainCount = mainArchivePlugins.Count(mod => enabledPlugins.Contains(mod));
                var textureCount = textureArchivePlugins.Count(mod => enabledPlugins.Contains(mod));

                // Build status text
                var statusBuilder = new StringBuilder();
                statusBuilder.Append($"Creations {CreationsPlugin.Count}, Other {Math.Abs(dataGridView1.RowCount - CreationsPlugin.Count)}, ");
                statusBuilder.Append($"Enabled: {enabledCount}, esm: {esmCount}, Archives: {ba2Count}, ");
                statusBuilder.Append($"Enabled - Main: {mainCount}, Textures: {textureCount}");
                if (dataGridView1.Columns["FileSize"].Visible)
                    statusBuilder.Append($", Total Size: {totalFileSize / 1048576:N2} GB"); // 1048576=1024 * 1024 for conversion to GB

                if (espCount > 0)
                    statusBuilder.Append($", esp files: {espCount}");

                StatText = statusBuilder.ToString();

                // Validate plugin consistency
                var otherPluginCount = dataGridView1.RowCount - CreationsPlugin.Count;
                Debug.Assert(otherPluginCount >= 0, "Plugins mismatch");

                if (otherPluginCount < 0)
                {
                    sbar4("Catalog/Plugins mismatch - Run game to solve");
                }
            }
            catch (Exception ex)
            {
                LogError($"Mod stats: {ex.Message}");
            }

            if (lastModifiedToolStripMenuItem.Checked)
            {
                var fileDates = Directory.EnumerateFiles(dataDirectory, "*.*")
                    .Where(f =>
                    f.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) ||
                    f.EndsWith(".esp", StringComparison.OrdinalIgnoreCase))
                    .ToDictionary(f => System.IO.Path.GetFileName(f), f => new FileInfo(f).LastWriteTime, StringComparer.OrdinalIgnoreCase);

                foreach (DataGridViewRow row in dataGridView1.Rows)
                {
                    if (row.IsNewRow)
                        continue;
                    string? fileName = row.Cells["PluginName"].Value?.ToString();

                    if (fileName != null && fileDates.TryGetValue(fileName, out DateTime modified))
                        row.Cells["LastModified"].Value = modified;
                }
            }
            return StatText;
        }

        private void ShowRecommendedColumns()
        {
            HideAllColumns();
            var enableItems = new[]
       {
    ("Group", toolStripMenuGroup),
    ("Version", toolStripMenuVersion),
    ("AuthorVersion", toolStripMenuAuthorVersion),
    ("Description", toolStripMenuDescription),
    ("Blocked", blockedToolStripMenuItem)
};
            var disableItems = new[]
            {
                ("TimeStamp", timeStampToolStripMenuItem),
                ("Achievements", toolStripMenuAchievements),
                ("CreationsID", toolStripMenuCreationsID),
                ("Files", toolStripMenuFiles),
                ("Index", toolStripMenuIndex),
                ("FileSize", toolStripMenuFileSize),
                ("URL", uRLToolStripMenuItem)
            };

            foreach (var (columnName, menuItem) in enableItems)
            {
                SetColumnVisibility(true, menuItem, dataGridView1.Columns[columnName]);
                Properties.Settings.Default[columnName] = true;
            }

            foreach (var (columnName, menuItem) in disableItems)
            {
                SetColumnVisibility(false, menuItem, dataGridView1.Columns[columnName]);
                Properties.Settings.Default[columnName] = false;
            }

            RefreshDataGrid();
        }

        private void ShowSplashScreen(bool fullScreen = false)
        {
            Form SS;
            /*if (devMode)
            {
                 SS = new frmSplashScreenVideo();
            }
            else*/
            SS = new frmSplashScreen(fullScreen);
            SS.Show();
        }

        private void ToggleTime()
        {
            timer2.Enabled = !timer2.Enabled;
            showTimeToolStripMenuItem.Checked = timer2.Enabled;
            Properties.Settings.Default.Showtime = showTimeToolStripMenuItem.Checked;
            if (!timer2.Enabled)
                sbar5("");
        }

        private void showTimeToolStripMenuItem_Click_1(object sender, EventArgs e) // Display date and time
        {
            ToggleTime();
        }

        private void starUIConfiguratorToolStripMenuItem_Click(object sender, EventArgs e) // Launch StarUI Configurator if installed
        {
            string workingDirectory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", GameName, "Data");
            string StarUI = System.IO.Path.Combine(workingDirectory, @"StarUI Configurator.bat");
            if (!String.IsNullOrEmpty(StarUI))
            {
                try
                {
                    ProcessStartInfo startInfo = new ProcessStartInfo
                    {
                        FileName = StarUI,
                        WorkingDirectory = workingDirectory,
                        UseShellExecute = true // Ensure this is true for WorkingDirectory to work
                    };

                    Process process = Process.Start(startInfo);
                    activityLog.WriteLog("Starting StarUI Configurator");
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                    MessageBox.Show(ex.Message);
                }
            }
            else
                MessageBox.Show("StarUI Configurator doesn't seem to be installed correctly.");
        }

        private void steamDBToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.OpenUrl("https://steamdb.info/app/1716740/depots/");
        }

        private void SwitchProfile(string ProfileName)
        {
            activityLog.WriteLog($"Profile selected {ProfileName}");

            if (!File.Exists(ProfileName))
                return;

            if (Properties.Settings.Default.CompareProfiles)
            {
                var currentProfile = File.ReadAllLines(System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt")).ToList();
                var newProfile = File.ReadAllLines(ProfileName).ToList();

                var Difference = newProfile.Except(currentProfile)
                                           .Where(s => s.StartsWith('*'))
                                           .Select(s => $"New Profile added: {s.Replace("*", string.Empty).Replace("#", string.Empty)}")
                                           .Concat(currentProfile.Except(newProfile)
                                           .Where(s => s.StartsWith('*'))
                                           .Select(s => $"Previous Profile removed: {s.Replace("*", string.Empty).Replace("#", string.Empty)}"))
                                           .ToList();

                if (Difference.Count > 0)
                {
                    var existingForm = System.Windows.Forms.Application.OpenForms.OfType<frmProfileCompare>().FirstOrDefault(); // Check if the form is already open
                    existingForm?.Close(); // Close the existing form
                    Form fpc = new frmProfileCompare(Difference);// Create and show a new instance of the form
                    fpc.Show();
                    if (log)
                        foreach (var item in Difference)
                            activityLog.WriteLog($"Profile compare - {item}");
                }
            }

            try
            {
                File.Copy(ProfileName, System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt"), true);
                Properties.Settings.Default.LastProfile = System.IO.Path.GetFileName(ProfileName);
                SaveSettings();
                isModified = false;
                InitDataGrid();
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
                MessageBox.Show(ex.Message, "Error switching profile", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private int SyncPlugins()
        {
            // 1) Validate game path
            if (!CheckGamePath() || string.IsNullOrEmpty(GamePath))
                return 0;

            sbar3("Updating...");
            statusStrip1.Refresh();

            // 2) Build the set of valid plugins BEFORE touching the grid.
            //    Beth files and blueprintships-* are excluded up front, so a single lookup
            //    answers "should this row exist?" and also gives the canonical on-disk casing.
            var beth = new HashSet<string>(tools.BethFiles, StringComparer.OrdinalIgnoreCase);
            var canonical = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var ordered = new List<string>(); // insertion order, used when appending new rows

            void Consider(string name)
            {
                if (beth.Contains(name) || IsExcludedPlugin(name))
                    return;

                if (canonical.TryAdd(name, name)) ordered.Add(name); // first occurrence wins
            }

            foreach (var name in tools.GetPluginList(Game))
                Consider(name);

            try
            {
                // One directory scan instead of three parallel ones.
                var buckets = new List<string>[PluginExtensions.Length];
                for (int i = 0; i < buckets.Length; i++) buckets[i] = new List<string>();

                string dataDir = System.IO.Path.Combine(GamePath, "Data");
                foreach (var path in Directory.EnumerateFiles(dataDir, "*.es?", System.IO.SearchOption.TopDirectoryOnly))
                {
                    var name = System.IO.Path.GetFileName(path);
                    for (int i = 0; i < PluginExtensions.Length; i++)
                    {
                        if (name.EndsWith(PluginExtensions[i], StringComparison.OrdinalIgnoreCase))
                        {
                            buckets[i].Add(name);
                            break;
                        }
                    }
                }

                // Keep the original esp -> esm -> esl grouping, but deterministic.
                foreach (var bucket in buckets)
                    foreach (var name in bucket)
                        Consider(name);
            }
            catch (Exception ex)
            {
                LogError("Error reading plugins " + ex.Message);
                MessageBox.Show(
                    $"Error reading plugin files: {ex.Message}",
                    "Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
                return 0;
            }

            // 3) Reconcile with the grid
            var rows = dataGridView1.Rows;
            int nameCol = dataGridView1.Columns["PluginName"].Index;
            int enabledCol = dataGridView1.Columns["ModEnabled"].Index;
            int colCount = dataGridView1.Columns.Count;
            bool activateNew = Properties.Settings.Default.ActivateNew;

            var seen = new HashSet<string>(rows.Count, StringComparer.OrdinalIgnoreCase);
            var removeIdx = new List<int>();
            var logEntries = log ? new List<string>() : null; // batched, written once

            int dupRemoved = 0, removed = 0, added = 0;

            dataGridView1.SuspendLayout();
            try
            {
                // 3a) Single pass over existing rows
                for (int i = 0; i < rows.Count; i++)
                {
                    var cell = rows[i].Cells[nameCol];
                    if (cell.Value is not string name || name.Length == 0) continue;

                    if (!seen.Add(name))
                    {
                        removeIdx.Add(i);
                        dupRemoved++;
                        logEntries?.Add($"Removing duplicate entry {name}");
                    }
                    else if (!canonical.TryGetValue(name, out var diskName))
                    {
                        removeIdx.Add(i);
                        removed++;
                        logEntries?.Add($"Removing {name} from Plugins.txt");
                    }
                    else if (!string.Equals(name, diskName, StringComparison.Ordinal))
                    {
                        cell.Value = diskName; // fix casing to match disk
                    }
                }

                // 3b) Remove bottom-up by index (already ascending, so no sort / no row search)
                int total = removeIdx.Count;
                for (int n = 0; n < total; n++)
                {
                    if (n % 10 == 0)
                    {
                        sbar($"Removing {total - n}");
                        statusStrip1.Refresh();
                    }
                    rows.RemoveAt(removeIdx[total - 1 - n]);
                }

                // 3c) Build all new rows, then add them in one call
                var newRows = new List<DataGridViewRow>();
                foreach (var file in ordered)
                {
                    if (seen.Contains(file)) continue;

                    bool isEsp = file.EndsWith(".esp", StringComparison.OrdinalIgnoreCase);
                    bool isMasterOrLight = file.Length > 4 &&
                        (file.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) ||
                         file.EndsWith(".esl", StringComparison.OrdinalIgnoreCase));

                    var values = new object[colCount];
                    values[enabledCol] = isMasterOrLight && activateNew;
                    values[nameCol] = file;

                    var row = new DataGridViewRow();
                    row.CreateCells(dataGridView1, values);
                    newRows.Add(row);

                    logEntries?.Add(isEsp
                        ? $"Warning .esp file found - not activated: {file}"
                        : $"Adding {file} to Plugins.txt");
                }

                if (newRows.Count > 0)
                {
                    rows.AddRange(newRows.ToArray());
                    added = newRows.Count;
                }
            }
            finally
            {
                dataGridView1.ResumeLayout(); // always runs, even if something above throws
            }

            // 4) Logging + persist
            if (logEntries?.Count > 0)
                activityLog.WriteLog(string.Join(Environment.NewLine, logEntries));

            int totalChanges = dupRemoved + added + removed;
            if (totalChanges > 0)
            {
                activityLog.WriteLog($"Plugins added: {added}, removed: {removed}, duplicates removed: {dupRemoved}");
                isModified = true;
                SavePlugins();
            }

            sbar3($"Update: {totalChanges} changes");
            return totalChanges;
        }

        private void systemToolStripMenuItem_Click(object sender, EventArgs e)
        {
            systemToolStripMenuItem.Checked = !systemToolStripMenuItem.Checked;
            Properties.Settings.Default.DarkMode = 2;
            lightToolStripMenuItem.Checked = false;
            darkToolStripMenuItem.Checked = false;
            SetTheme();
            SetThemeMessage();
        }

        private void timer1_Tick(object sender, EventArgs e)
        {
            timer1.Stop();
            this.Close();
        }

        private void timer2_Tick(object sender, EventArgs e) // Used for date / time display, ticks once per second.
        {
            DateTime now = DateTime.Now;
            sbar5(now.ToString("ddd, d MMM yyyy - hh:mm tt", CultureInfo.CurrentCulture.DateTimeFormat));
        }

        private void timeStampToolStripMenuItem_Click(object sender, EventArgs e)
        {
            timeStampToolStripMenuItem.Checked = !timeStampToolStripMenuItem.Checked;
            if (timeStampToolStripMenuItem.Checked)
                dataGridView1.Columns["TimeStamp"].Visible = true;
            else
                dataGridView1.Columns["TimeStamp"].Visible = false;
            Properties.Settings.Default.TimeStamp = timeStampToolStripMenuItem.Checked;
        }

        private void ToggleProfiles()
        {
            toolStripMenuProfilesOn.Checked = !toolStripMenuProfilesOn.Checked;
            Properties.Settings.Default.ProfileOn = toolStripMenuProfilesOn.Checked;
            Profiles = toolStripMenuProfilesOn.Checked;
            chkProfile.Checked = toolStripMenuProfilesOn.Checked;

            if (Profiles) GetProfiles();
        }

        private void toggleToolStripMenuItem_Click(object sender, EventArgs e) // Log Toggle
        {
            toggleToolStripMenuItem.Checked = Properties.Settings.Default.Log = log = !toggleToolStripMenuItem.Checked;
            if (activityLog is null)
                EnableLog();
            btnLog.Font = new System.Drawing.Font(btnLog.Font, log ? FontStyle.Bold : FontStyle.Regular);
            SaveSettings();
        }

        private void toolStripClearLogRow_Click(object sender, EventArgs e)
        {
            rtbLog.Clear();
        }

        private void toolStripMenAddRemoveContext_Click(object sender, EventArgs e)
        {
            SyncPlugins();
        }

        private void toolStripMenuAchievements_Click(object sender, EventArgs e)
        {
            toolStripMenuAchievements.Checked = !toolStripMenuAchievements.Checked;
            dataGridView1.Columns["Achievements"].Visible = toolStripMenuAchievements.Checked;
            Properties.Settings.Default.Achievements = toolStripMenuAchievements.Checked;
        }

        private void toolStripMenuAddRemoveToProfile_Click(object sender, EventArgs e) // Enable/disable selected mods to different profile(s)
        {
            if (ActiveOnly && dataGridView1.SelectedRows.Count > 1)
            {
                MessageBox.Show("Please disable Active Only filter to use this feature", "Mods may be disabled or enabled unintentionally");
                return;
            }
            List<string> profiles = new();

            if (cmbProfile.Items.Count == 0 || cmbProfile.SelectedItem is null)
            {
                MessageBox.Show("No valid profiles found");
                return;
            }

            foreach (var item in cmbProfile.Items)
            {
                profiles.Add(item.ToString());
            }
            profiles.Remove(cmbProfile.SelectedItem.ToString()); // Remove current profile from list

            foreach (DataGridViewRow selectedRow in dataGridView1.SelectedRows)
            {
                try
                {
                    if (selectedRow.Cells["PluginName"].Value != null) // Ensure the cell value is not null
                    {
                        frmAddModToProfile addMod = new(profiles, selectedRow.Cells["PluginName"].Value.ToString(), GameName);
                        addMod.ShowDialog(cmbProfile);
                    }
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                }
            }

            if (Tools.ConfirmAction("Run update/sort on all profiles", "Update All Profiles?",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                UpdateAllProfiles();
            dataGridView1.Focus();
        }

        private void toolStripMenuAuthorVersion_Click(object sender, EventArgs e) // View author column
        {
            toolStripMenuAuthorVersion.Checked = !toolStripMenuAuthorVersion.Checked;
            dataGridView1.Columns["AuthorVersion"].Visible = toolStripMenuAuthorVersion.Checked;
            Properties.Settings.Default.AuthorVersion = toolStripMenuAuthorVersion.Checked;
        }

        private void toolStripMenuAutoClean_Click(object sender, EventArgs e)
        {
            sbar($"Changes made: {SyncPlugins().ToString()}");
        }

        private void toolStripMenuAutoDelccc_Click(object sender, EventArgs e)
        {
            toolStripMenuAutoDelccc.Checked = !toolStripMenuAutoDelccc.Checked;
            Properties.Settings.Default.AutoDelccc = toolStripMenuAutoDelccc.Checked;
        }

        private void toolStripMenuBackup_Click(object sender, EventArgs e)
        {
            BackupPlugins();
        }

        private void toolStripMenuBGSStarfield_Click(object sender, EventArgs e)
        {
            Tools.OpenUrl("https://discord.com/channels/784542837596225567/1083043812949110825");
        }

        private void toolStripMenuBGSX_Click(object sender, EventArgs e)
        {
            Tools.OpenUrl("https://x.com/StarfieldGame");
        }

        private void toolStripMenuBottom_Click(object sender, EventArgs e)
        {
            MoveBottom();
        }

        private void toolStripMenuCatalog_Click(object sender, EventArgs e)
        {
            CheckCatalog();
        }

        private void toolStripMenuCleanup_Click(object sender, EventArgs e)
        {
            RemoveMissing();
        }

        private void toolStripMenuCreations_Click(object sender, EventArgs e)
        {
            Tools.OpenUrl($"https://creations.bethesda.net/en/{GameName}/all?platforms=PC&sort=latest_uploaded");
        }

        private void toolStripMenuCreationsID_Click(object sender, EventArgs e)
        {
            toolStripMenuCreationsID.Checked = !toolStripMenuCreationsID.Checked;
            dataGridView1.Columns["CreationsID"].Visible = toolStripMenuCreationsID.Checked;
            Properties.Settings.Default.CreationsID = toolStripMenuCreationsID.Checked;
        }

        private void toolStripMenuCustom_Click(object sender, EventArgs e)
        {
            if (!GameSwitchWarning())
                return;

            string CustomEXEFolder;

            CustomEXEFolder = Properties.Settings.Default.CustomEXE;

            System.Windows.Forms.OpenFileDialog OpenEXE = new()
            {
                InitialDirectory = CustomEXEFolder,
                Filter = "exe File|*.exe",
                Title = "Select custom game executable"
            };

            DialogResult result = OpenEXE.ShowDialog();
            if (DialogResult.OK == result)
            {
                if (OpenEXE.FileName != "")
                {
                    Properties.Settings.Default.CustomEXE = OpenEXE.FileName;
                    SaveSettings();
                }
            }

            toolStripMenuCustom.Checked = !toolStripMenuCustom.Checked;
            if (toolStripMenuCustom.Checked)
            {
                GameVersion = Custom;
                UpdateGameVersion();
                toolStripMenuSteam.Checked = false;
                toolStripMenuMS.Checked = false;
                gameVersionSFSEToolStripMenuItem.Checked = false;

                Properties.Settings.Default.GameVersion = GameVersion;
                SaveSettings();
            }
        }

        private void toolStripMenuDelContext_Click(object sender, EventArgs e)
        {
            DeleteLines();
        }

        private void toolStripMenuDelete_Click(object sender, EventArgs e)
        {
            DeleteLines();
        }

        private void toolStripMenuDeleteCCC_Click(object sender, EventArgs e)
        {
            Delccc(true);
        }

        private void toolStripMenuDeleteLine_Click(object sender, EventArgs e)
        {
            if (dataGridView1.CurrentRow is not null)
                dataGridView1.Rows.RemoveAt(dataGridView1.CurrentRow.Index);
        }

        private void toolStripMenuDescription_Click(object sender, EventArgs e)
        {
            toolStripMenuDescription.Checked = !toolStripMenuDescription.Checked;
            dataGridView1.Columns["Description"].Visible = toolStripMenuDescription.Checked;
            Properties.Settings.Default.Description = toolStripMenuDescription.Checked;
        }

        private void toolStripMenuDisableAll_Click(object sender, EventArgs e)
        {
            if (Tools.ConfirmAction("This will reset your current load order", "Disable all mods?", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) == DialogResult.Yes || NoWarn)
                DisableAll();
        }

        private void toolStripMenuDown_Click(object sender, EventArgs e)
        {
            MoveDown();
        }

        private void toolStripMenuEditPlugins_Click(object sender, EventArgs e)
        {
            Tools.OpenFile(System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt"));
        }

        private void toolStripMenuEnableAll_Click(object sender, EventArgs e)
        {
            if (Tools.ConfirmAction("This will reset your current load order", "Enable all mods?", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) == DialogResult.Yes || NoWarn)
                EnableAll();
        }

        private void toolStripMenuEnableDisable_Click(object sender, EventArgs e)
        {
            EnableDisable();
        }

        private void toolStripMenuExploreAppData_Click(object sender, EventArgs e)
        {
            Tools.OpenDirectory(Tools.GameAppData);
        }

        private void toolStripMenuExploreCommon_Click(object sender, EventArgs e)
        {
            Tools.OpenDirectory(Tools.CommonFolder);
            sbar3("Restart the application for any changes to take effect");
        }

        private void toolStripMenuExploreData_Click(object sender, EventArgs e)
        {
            Tools.OpenDirectory(System.IO.Path.Combine(GamePath, "Data"));
        }

        private void toolStripMenuExploreGameDocs_Click(object sender, EventArgs e)
        {
            Tools.OpenDirectory(tools.GameDocuments);
        }

        private void toolStripMenuExportCSV_Click(object sender, EventArgs e) // Export DataGridView to CSV file
        {
            int i, j, ExportedLines = 0;

            System.Windows.Forms.SaveFileDialog ExportActive = new()
            {
                Filter = "CSV File|*.csv",
                Title = "Export to CSV",
                FileName = "Plugins.csv",
            };

            DialogResult dlgResult = ExportActive.ShowDialog();
            if (dlgResult == DialogResult.OK)
            {
                try
                {
                    using (StreamWriter sw = new StreamWriter(ExportActive.FileName))
                    {
                        // Write the headers
                        for (i = 0; i < dataGridView1.Columns.Count; i++)
                        {
                            sw.Write(dataGridView1.Columns[i].HeaderText);
                            if (i < dataGridView1.Columns.Count - 1) sw.Write(",");
                        }
                        sw.WriteLine();

                        // Write the data
                        for (i = 0; i < dataGridView1.Rows.Count; i++) // Rows
                        {
                            if (ActiveOnly && !(bool)dataGridView1.Rows[i].Cells["ModEnabled"].Value)
                                continue;

                            ExportedLines++;
                            for (j = 0; j < dataGridView1.Columns.Count; j++) // Columns
                            {
                                sw.Write(dataGridView1.Rows[i].Cells[j].Value);
                                if (j < dataGridView1.Columns.Count - 1) sw.Write(",");
                            }
                            sw.WriteLine();
                        }
                    }

                    if (Tools.ConfirmAction("Open exported file?", "Export Complete", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        Process.Start("explorer.exe", ExportActive.FileName);
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                    MessageBox.Show("Error while exporting data: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }

                if (ExportedLines == 0)
                {
                    sbar3("Nothing to export");
                    return;
                }
            }
        }

        private void toolStripMenuExportMods_Click(object sender, EventArgs e)
        {
            var exportDialog = new System.Windows.Forms.SaveFileDialog
            {
                Filter = "Txt File|*.txt",
                Title = "Export Active Plugins",
                FileName = "Plugins.txt"
            };

            if (exportDialog.ShowDialog() != DialogResult.OK)
                return;

            var exportMods = new List<string>();
            string currentGroup = string.Empty;

            foreach (DataGridViewRow row in dataGridView1.Rows)
            {
                if (row.Cells["ModEnabled"].Value is bool enabled && enabled)
                {
                    if (row.Visible)
                    {
                        string group = row.Cells["Group"].Value?.ToString();
                        if (!string.IsNullOrEmpty(group) && group != currentGroup)
                        {
                            currentGroup = group;
                            exportMods.Add("\n# " + currentGroup);
                        }

                        string pluginName = row.Cells["PluginName"].Value?.ToString() ?? string.Empty;
                        exportMods.Add("*" + pluginName);
                    }
                }
            }

            if (exportMods.Count == 0)
            {
                sbar3("Nothing to export");
                return;
            }

            // Remove the extra newline from the very first group header if needed.
            if (exportMods[0].StartsWith("\n# "))
                exportMods[0] = exportMods[0].Substring(1);

            string header = $"# Exported active mod list from hst Creations Mod Manager - {GameName}.";
            if (Profiles)
                header += " Using profile " + cmbProfile.Text;

            using (StreamWriter writer = new StreamWriter(exportDialog.FileName))
            {
                writer.WriteLine(header);
                writer.WriteLine();
                foreach (string line in exportMods)
                {
                    writer.WriteLine(line);
                }
            }

            sbar3("Export done");
            if (Tools.ConfirmAction("Open exported file", "", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                Process.Start("explorer.exe", exportDialog.FileName);
        }

        private void toolStripMenuFiles_Click(object sender, EventArgs e)
        {
            toolStripMenuFiles.Checked = !toolStripMenuFiles.Checked;
            dataGridView1.Columns["Files"].Visible = toolStripMenuFiles.Checked;
            Properties.Settings.Default.Files = toolStripMenuFiles.Checked;
        }

        private void toolStripMenuFileSize_Click(object sender, EventArgs e)
        {
            toolStripMenuFileSize.Checked = !toolStripMenuFileSize.Checked;
            dataGridView1.Columns["FileSize"].Visible = toolStripMenuFileSize.Checked;
            Properties.Settings.Default.FileSize = toolStripMenuFileSize.Checked;
        }

        private void toolStripMenuGitHub_Click(object sender, EventArgs e)
        {
            Tools.OpenUrl("https://github.com/hst12/Starfield-Tools---ContentCatalog.txt-fixer");
        }

        private void toolStripMenuGroup_Click(object sender, EventArgs e)
        {
            toolStripMenuGroup.Checked = !toolStripMenuGroup.Checked;
            dataGridView1.Columns["Group"].Visible = toolStripMenuGroup.Checked;
            Properties.Settings.Default.Group = toolStripMenuGroup.Checked;
        }

        private void toolStripMenuIndex_Click(object sender, EventArgs e)
        {
            toolStripMenuIndex.Checked = !toolStripMenuIndex.Checked;
            dataGridView1.Columns["Index"].Visible = toolStripMenuIndex.Checked;
            Properties.Settings.Default.Index = toolStripMenuIndex.Checked;
            if (toolStripMenuIndex.Checked)
                RefreshDataGrid();
        }

        private void toolStripMenuInstall_Click(object sender, EventArgs e)
        {
            InstallMod();
        }

        private void toolStripMenuInstallMod_Click(object sender, EventArgs e)
        {
            InstallMod();
        }

        private void toolStripMenuItemDeletePlugins_Click(object sender, EventArgs e)
        {
            if (Tools.ConfirmAction("Are you sure you want to delete Plugins.txt?", "This will delete Plugins.txt",
                MessageBoxButtons.YesNo) == DialogResult.No)
                return;
            tools.DeleteFileToBin(System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt"));
        }

        private void toolStripMenuItemHideAll_Click(object sender, EventArgs e)
        {
            // Hide all columns in the DataGridView except active status and plugin name
            HideAllColumns();
        }

        private void toolStripMenuLoadingScreen_Click(object sender, EventArgs e)
        {
            openFileDialog1.Filter = "Image Files|*.jpg;*.jpeg;*.png;*.bmp|All Files (*.*)|*.*\"";
            openFileDialog1.FileName = "";
            openFileDialog1.Title = "Choose a loadscreen image";
            DialogResult LoadScreen = openFileDialog1.ShowDialog();
            if (LoadScreen == DialogResult.OK)
            {
                if (openFileDialog1.FileName != "")
                {
                    Properties.Settings.Default.LoadScreenFilename = openFileDialog1.FileName;
                    Properties.Settings.Default.RandomLoadScreen = false;
                    randomToolStripMenuItem.Checked = false;
                    Properties.Settings.Default.LoadScreenSequence = false;
                    sequenceToolStripMenuItem.Checked = false;
                }
            }
        }

        private void toolStripMenuLoadScreenPreview_Click(object sender, EventArgs e)
        {
            ShowSplashScreen(false);
        }

        private void toolStripMenuLoot_Click(object sender, EventArgs e)
        {
            SetCurrentIndex();
            RunLOOT(false);
            GetPreviousIndex();
        }

        private void toolStripMenuLootAutoSort_Click(object sender, EventArgs e)
        {
            RunLOOT(true);
        }

        private void toolStripMenuLootPath_Click(object sender, EventArgs e)
        {
            SetLOOTPath();
        }

        private void toolStripMenuLOOTToggle_Click(object sender, EventArgs e)
        {
            toolStripMenuLOOTToggle.Checked = !toolStripMenuLOOTToggle.Checked;
            Properties.Settings.Default.LOOTEnabled = toolStripMenuLOOTToggle.Checked;
            if (toolStripMenuLOOTToggle.Checked)
            {
                ReadLOOTGroups();
                InitDataGrid();
            }
        }

        private void toolStripMenuMS_Click(object sender, EventArgs e)
        {
            if (!GameSwitchWarning())
                return;
            toolStripMenuMS.Checked = true;
            toolStripMenuSteam.Checked = false;
            toolStripMenuCustom.Checked = false;
            gameVersionSFSEToolStripMenuItem.Checked = false;
            GameVersion = MS;
            UpdateGameVersion();
        }

        private void toolStripMenuNexus_Click(object sender, EventArgs e)
        {
            Tools.OpenUrl($"https://www.nexusmods.com/games/{GameName.ToLower()}/mods");
        }

        private void toolStripMenuProfilesOn_Click(object sender, EventArgs e)
        {
            ToggleProfiles();
        }

        private void toolStripMenuRefresh_Click(object sender, EventArgs e)
        {
            RefreshDataGrid();
        }

        private void toolStripMenuResetGameCustom_Click(object sender, EventArgs e)
        {
            ResetGameCustomINI(true);
        }

        private void toolStripMenuResetWindow_Click(object sender, EventArgs e)
        {
            ResetWindowSize();
        }

        private void toolStripMenuRestore_Click(object sender, EventArgs e)
        {
            RestorePlugins();
        }

        private void toolStripMenuRun_Click(object sender, EventArgs e)
        {
            RunGame();
        }

        private void toolStripMenuRunCustom_Click(object sender, EventArgs e)
        {
            RunGame();
        }

        private void toolStripMenuRunMS_Click(object sender, EventArgs e)
        {
            RunGame();
        }

        private void toolStripMenuScanMods_Click(object sender, EventArgs e)
        {
            AddMissing();
        }

        private void toolStripMenuShortcuts_Click(object sender, EventArgs e)
        {
            try
            {
                Process.Start("explorer.exe", System.IO.Path.Combine(Tools.DocumentationFolder, "Shortcuts.txt"));
            }
            catch (Exception ex)
            {
                LogError("Error opening Shortcuts.txt " + ex.Message);
                MessageBox.Show(ex.Message, "Error opening Shortcuts.txt");
            }
        }

        private void toolStripMenuShowRecommended_Click(object sender, EventArgs e)
        {
            ShowRecommendedColumns();
        }

        private void toolStripMenuSteam_Click(object sender, EventArgs e)
        {
            if (GameVersion == MS)
                if (!GameSwitchWarning())
                    return;

            toolStripMenuSteam.Checked = true;
            toolStripMenuMS.Checked = false;
            toolStripMenuCustom.Checked = false;
            gameVersionSFSEToolStripMenuItem.Checked = false;
            GameVersion = Steam;
            UpdateGameVersion();
        }

        private void toolStripMenuTop_Click(object sender, EventArgs e)
        {
            MoveTop();
        }

        private void toolStripMenuUninstall_Click(object sender, EventArgs e)
        {
            UninstallMod();
        }

        private void toolStripMenuUninstallContext_Click(object sender, EventArgs e)
        {
            UninstallMod();
        }

        private void toolStripMenuUp_Click(object sender, EventArgs e)
        {
            MoveUp();
        }

        private void toolStripMenuVersion_Click(object sender, EventArgs e) // View version column
        {
            toolStripMenuVersion.Checked = !toolStripMenuVersion.Checked;
            if (toolStripMenuVersion.Checked)
                dataGridView1.Columns["Version"].Visible = true;
            else
                dataGridView1.Columns["Version"].Visible = false;
            Properties.Settings.Default.Version = toolStripMenuVersion.Checked;
        }

        private void toolStripMenuViewWebSite_Click(object sender, EventArgs e)
        {
            foreach (DataGridViewRow selectedRow in dataGridView1.SelectedRows)
            {
                if (selectedRow.Cells["URL"].Value is string url && !string.IsNullOrEmpty(url))
                {
                    Tools.OpenUrl(url); // Open website in default browser
                }
                else
                {
                    sbar($"No link for {selectedRow.Cells["PluginName"].Value}");
                }
            }
        }

        private void txtSearchBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
                FindMod();
        }

        private void uIToEditGameCustominiToolStripMenuItem_Click(object sender, EventArgs e)
        {
            frmGameCustomINI fci = new();
            fci.ShowDialog();
            string PluginsPath = System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt"),
        // Check if loose files are enabled
        LooseFilesDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", GameName),
        filePath = System.IO.Path.Combine(LooseFilesDir, GameName + "Custom.ini");
            LooseFiles = false;
            try
            {
                var CustomINI = File.ReadAllLines(filePath);
                foreach (var lines in CustomINI)
                {
                    if (lines.Contains("bInvalidateOlderFiles"))
                    {
                        Properties.Settings.Default.LooseFiles = true;
                        SaveSettings();
                        LooseFiles = true;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                LogError(ex.Message);
            }
            if (LooseFiles)
                sbar("Loose Files Enabled");
            else
                sbar("Loose Files Disabled");
            looseFilesDisabledToolStripMenuItem.Checked = LooseFiles;
        }

        private int UndoVortexChanges(bool ConfirmPrompt)  // true to confirm
        {
            int ChangeCount = 0;

            if (ConfirmPrompt)
            {
                DialogResult DialogResult = MessageBox.Show("Are you sure?", "This will remove all changes made by Vortex",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Stop);
                if (DialogResult != DialogResult.Yes)
                    return 0;
            }

            string FolderPath = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", Tools.GameName);
            if (File.Exists(System.IO.Path.Combine(FolderPath, GameName + "Custom.ini.base")))
            {
                File.Copy(System.IO.Path.Combine(FolderPath, GameName + "Custom.ini.base"), System.IO.Path.Combine(FolderPath, GameName + "Custom.ini"), true);
                tools.DeleteFileToBin(System.IO.Path.Combine(FolderPath, GameName + "Custom.ini.base"));
                ChangeCount++;
            }
            if (File.Exists(System.IO.Path.Combine(FolderPath, GameName + "Prefs.ini.base")))
            {
                File.Copy(System.IO.Path.Combine(FolderPath, GameName + "Prefs.ini.base"), System.IO.Path.Combine(FolderPath, GameName + "Prefs.ini"), true);
                tools.DeleteFileToBin(System.IO.Path.Combine(FolderPath, GameName + "Prefs.ini.base"));
                ChangeCount++;
            }
            ChangeCount += CheckAndDeleteINI($"{GameName}.ini");
            ChangeCount += CheckAndDeleteINI($"{GameName}.ini.baked");
            ChangeCount += CheckAndDeleteINI($"{GameName}Custom.ini.baked");
            ChangeCount += CheckAndDeleteINI($"{GameName}Prefs.ini.baked");
            ChangeCount += CheckAndDeleteINI($"{GameName}.ini.base");
            LooseFiles = false;
            LooseFilesOnOff(false);
            LooseFilesMenuUpdate();
            if (Delccc())
                ChangeCount++;
            if (ChangeCount > 0)
            {
                sbar3(ChangeCount + " Change(s) made to Vortex created files");
                activityLog.WriteLog($"{ChangeCount} Vortex changes undone");
            }
            return ChangeCount;
        }

        private void undoVortexChangesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            UndoVortexChanges(true);
        }

        private void UninstallMod()
        {
            if (dataGridView1.SelectedRows.Count == 0)
            {
                sbar2("No rows selected for uninstallation.");
                return;
            }

            if (!CheckGamePath()) // Game path folder needs to be set
                return;

            List<string> files = new();
            string directoryPath = GamePath + "\\Data\\";

            // Create a copy of selected rows to avoid collection-modification issues.
            var selectedRows = dataGridView1.SelectedRows.Cast<DataGridViewRow>().ToList();
            string dataDirectory = System.IO.Path.Combine(GamePath, "Data");

            var dlg = DialogResult.None;
            foreach (var row in selectedRows)
            {
                // Get the mod name from the PluginName cell (before the first dot).
                string pluginName = row.Cells["PluginName"].Value?.ToString() ?? string.Empty;

                List<string> similarFiles = Directory.GetFiles(directoryPath, System.IO.Path.GetFileNameWithoutExtension(pluginName) + "*.esm").ToList();
                if (similarFiles.Count > 1)
                {
                    frmGenericTextList frmsimilarMods = new frmGenericTextList("Warning: Similar named mods. Uninstall aborted", similarFiles);
                    frmsimilarMods.ShowDialog();
                    return;
                }

                int dotIndex = pluginName.LastIndexOf('.');
                if (dotIndex < 0)
                    continue;

                string modName = pluginName.Substring(0, dotIndex);

                activityLog.WriteLog($"Starting uninstall for mod: {pluginName}");
                dlg = Tools.ConfirmAction(
                        $"This will delete all files related to the '{pluginName}' mod",
                        $"Delete {pluginName} - Are you sure?",
                        MessageBoxButtons.YesNoCancel);
                if (dlg == DialogResult.Yes || NoWarn)
                {
                    isModified = true;
                    dataGridView1.Rows.Remove(row);

                    // Build the base file path.
                    string modBasePath = System.IO.Path.Combine(dataDirectory, modName);

                    /*string[] patterns = { ".esp",".esl" }; // Delete .esp and .esl files
                    foreach (var pattern in patterns)
                    {
                        string modFile = modBasePath + pattern;
                        if (File.Exists(modFile))
                        {
                            File.Delete(modFile);
                            activityLog.WriteLog($"Deleted: {modFile}");
                            SavePlugins();
                            sbar3($"{modFile} uninstalled");
                            continue;
                        }
                    }*/
                    if (pluginName.EndsWith(".esp", StringComparison.OrdinalIgnoreCase))
                    {
                        string modFile = modBasePath + System.IO.Path.GetExtension(pluginName);
                        if (File.Exists(modFile))
                        {
                            tools.DeleteFileToBin(modFile);
                            isModified = true;
                        }
                        //dataGridView1.Rows.Remove(row);
                        continue;
                    }
                    // Define the file extensions for the mod files to delete.
                    var extensions = new string[]
                    {
                ".esm",
                " - textures.ba2",
                " - Textures_xbox.ba2",
                " - main_xbox.ba2",
                " - main.ba2",
                " - voices_de.ba2",
                " - voices_en.ba2",
                " - voices_es.ba2",
                " - voices_fr.ba2",
                " - voices_ja.ba2"
                    };

                    // Loop over each extension and delete the file if it exists.
                    foreach (var ext in extensions)
                    {
                        string filePath = modBasePath + ext;
                        if (File.Exists(filePath))
                            tools.DeleteFileToBin(filePath);
                    }

                    // match files like 'modname - textures.ba2', 'modname - textures01.ba2', 'modname - textures02.ba2', etc.
                    directoryPath = GamePath + "\\Data\\";
                    string[] textureFiles = Directory.GetFiles(directoryPath, modName + "* - textures*.ba2");

                    foreach (string file in textureFiles)
                    {
                        tools.DeleteFileToBin(file);
                    }

                    // match files like 'modname - main.ba2', 'modname - main01.ba2', 'modname - main02.ba2', etc.
                    string[] mainFiles = Directory.GetFiles(directoryPath, modName + "* - main*.ba2");

                    foreach (string file in mainFiles)
                    {
                        tools.DeleteFileToBin(file);
                    }

                    SavePlugins();
                    sbar3($"Mod '{modName}' uninstalled.");
                }
                else
                {
                    sbar2($"Un-install of '{pluginName}' cancelled.");
                    activityLog.WriteLog($"Un-install of {pluginName} cancelled");
                    if (dlg == DialogResult.Cancel)
                        return;
                }
            }
        }

        private void UpdateAllProfiles()
        {
            // Cache current UI settings
            var activeProfile = cmbProfile.SelectedItem?.ToString();
            bool wasActiveOnly = ActiveOnly;
            bool wasCompareMode = Properties.Settings.Default.CompareProfiles;
            bool wasModStats = Properties.Settings.Default.ModStats;
            int totalChanges = 0;

            activityLog.WriteLog("Updating all profiles");

            // Temporarily disable CompareProfiles, ModStats and ActiveOnly filters
            Properties.Settings.Default.CompareProfiles = false;
            Properties.Settings.Default.ModStats = false;
            if (ActiveOnly)
                ActiveOnlyToggle();

            // Grab a snapshot of profile names
            var profiles = cmbProfile.Items
                                      .Cast<object>()
                                      .Select(o => o.ToString())
                                      .Where(n => !string.IsNullOrEmpty(n))
                                      .ToArray();

            if (profiles.Length == 0 || activeProfile is null)
            {
                MessageBox.Show("No valid profiles found");
                activityLog.WriteLog("No valid profiles found");

                // Restore original state
                if (wasActiveOnly) ActiveOnlyToggle();
                Properties.Settings.Default.CompareProfiles = wasCompareMode;
                Properties.Settings.Default.ModStats = wasModStats;
                return;
            }

            // Profile folder path
            string profileFolder = System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName);

            // Iterate once per profile
            foreach (var name in profiles)
            {
                string path = System.IO.Path.Combine(profileFolder, name);
                SwitchProfile(path);
                RefreshDataGrid();
                totalChanges += SyncPlugins();

                if (AutoSort)
                {
                    sbar($"Sorting {name}");
                    totalChanges += RunLOOT(true); // Increment if LOOT made changes
                }
            }

            // Restore the original profile & UI state
            SwitchProfile(System.IO.Path.Combine(profileFolder, activeProfile));
            RefreshDataGrid();

            if (wasActiveOnly)
                ActiveOnlyToggle();

            // Restore CompareProfiles and persist settings
            Properties.Settings.Default.CompareProfiles = wasCompareMode;
            Properties.Settings.Default.ModStats = wasModStats;
            SaveSettings();

            sbar3($"Changes made: {totalChanges}");
            activityLog.WriteLog($"Update All Profiles – total changes: {totalChanges}");
            progressBar1.Hide();
        }

        private void updateAllProfilesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            UpdateAllProfiles();
            // Close all instances of frmGenericTextList
            foreach (Form frm in System.Windows.Forms.Application.OpenForms.OfType<frmGenericTextList>().ToList())
            {
                frm.Close();
            }
        }

        private async void updateArchivedModsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            await UpdateArchiveModsAsync();
        }

        private async Task UpdateArchiveModsAsync()
        {
            cancellationTokenSource = new CancellationTokenSource();
            try
            {
                await UpdateBackupAsync(cancellationTokenSource.Token);
            }
            catch (OperationCanceledException)
            {
                MessageBox.Show("Task was aborted!");
            }
            finally
            {
                cancellationTokenSource.Dispose();
            }
        }

        private async Task UpdateBackupAsync(CancellationToken token)
        {
            List<string> files = new();
            int modsArchived = 0;

            if (!CheckGamePath()) // Abort if game path not set
                return;

            string directoryPath = System.IO.Path.Combine(GamePath, "Data");

            using FolderBrowserDialog folderBrowserDialog = new();
            folderBrowserDialog.Description = "Choose folder to archive the mods to";
            folderBrowserDialog.InitialDirectory = Properties.Settings.Default.BackupDirectory;
            if (folderBrowserDialog.ShowDialog() == DialogResult.OK)
            {
                sbar("Press F12 to stop operation");
                string selectedFolderPath = folderBrowserDialog.SelectedPath;
                Properties.Settings.Default.BackupDirectory = selectedFolderPath;
                SaveSettings();

                foreach (DataGridViewRow row in dataGridView1.Rows)
                {
                    if (token.IsCancellationRequested)
                    {
                        sbar3("Archive creation cancelled");
                        return;
                    }

                    System.Windows.Forms.Application.DoEvents();

                    if (row.Cells["PluginName"].Value is not string ModNameRaw) continue;
                    string ModName = ModNameRaw[..ModNameRaw.LastIndexOf('.')]; // Get current mod name
                    string ModFile = System.IO.Path.Combine(directoryPath, ModName); // Add esp, esm, and archives to files list

                    if (File.Exists(ModFile + ".esp"))
                        files.Add(ModFile + ".esp");

                    if (File.Exists(ModFile + ".esm"))
                        files.Add(ModFile + ".esm");

                    foreach (var textureFile in Directory.EnumerateFiles(directoryPath, ModName + " - textures*.ba2"))
                    {
                        if (File.Exists(textureFile))
                            files.Add(textureFile);
                    }

                    foreach (var mainFile in Directory.EnumerateFiles(directoryPath, ModName + " - main*.ba2"))
                    {
                        if (File.Exists(mainFile))
                            files.Add(mainFile);
                    }

                    if (File.Exists(ModFile + " - voices_en.ba2"))
                        files.Add(ModFile + " - voices_en.ba2");

                    string zipPath = System.IO.Path.Combine(selectedFolderPath, ModName) + ".zip"; // Choose path to Zip it

                    // Check if archive already exists, bail out on user cancel
                    if (!File.Exists(zipPath))
                    {
                        sbar($"Creating archive for {ModName}...");
                        statusStrip1.Refresh();
                        activityLog.WriteLog($"Creating archive for {ModName} at {zipPath}");
                        CreateZipFromFiles(files, zipPath); // Make zip
                        sbar($"{ModName} archived");
                        statusStrip1.Refresh();
                        modsArchived++;
                    }
                    files.Clear();
                }
                sbar(modsArchived + " Mod(s) archived");
                if (modsArchived > 0)
                    activityLog.WriteLog($"{modsArchived} mods archived to {selectedFolderPath}");
                else
                    activityLog.WriteLog("No new mods found to archive");
            }
        }

        private void UpdateGameVersion() // Display game version
        {
            Properties.Settings.Default.GameVersion = GameVersion;
            if (Properties.Settings.Default.GamePath == "")
            {
                GamePath = tools.SetGamePath();
                if (GameVersion != MS)
                {
                    Properties.Settings.Default.GamePath = GamePath;
                }
                else
                {
                    Properties.Settings.Default.GamePathMS = GamePath;
                }
            }

            if (Properties.Settings.Default.GamePathMS == "" && GameVersion == MS)
            {
                GamePath = tools.SetGamePathMS();
                Properties.Settings.Default.GamePathMS = GamePath;
                SaveSettings();
            }

            SaveSettings();
            if (GameVersion != MS)
                GamePath = Properties.Settings.Default.GamePath;
            else
            {
                GamePath = Properties.Settings.Default.GamePathMS;
                RefreshDataGrid();
            }
            activityLog.WriteLog($"Game version set to {GameVersion}");
            GameVersionDisplay();
        }

        private void UpdatePlugins()
        {
            int changes = SyncPlugins();
            if (AutoSort && changes > 0)
                RunLOOT(true);

            sbar($"Changes made: {changes}");
            activityLog.WriteLog($"Update check. Changes made: {changes}");
        }

        private void uRLToolStripMenuItem_Click(object sender, EventArgs e)
        {
            uRLToolStripMenuItem.Checked = !uRLToolStripMenuItem.Checked;
            if (uRLToolStripMenuItem.Checked)
                dataGridView1.Columns["URL"].Visible = true;
            else
                dataGridView1.Columns["URL"].Visible = false;
            Properties.Settings.Default.URL = uRLToolStripMenuItem.Checked;
        }

        private void videoLoadscreenToolStripMenuItem_Click(object sender, EventArgs e)
        {
            /*frmSplashScreenVideo ssVideo = new();
            ssVideo.Show();*/
        }

        private void viewLogToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ShowLog();
        }

        private void vortexToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (Properties.Settings.Default.VortexPath != "")
            {
                try
                {
                    var result = Process.Start(Properties.Settings.Default.VortexPath);
                    if (result != null)
                    {
                        SaveSettings();
                        activityLog.WriteLog("Starting Vortex");
                        System.Windows.Forms.Application.Exit();
                    }
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                    MessageBox.Show(ex.Message);
                }
            }
            else
                MessageBox.Show("Vortex doesn't seem to be installed.");
        }

        private void webPageToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.OpenUrl("https://www.nexusmods.com/starfield/mods/10432?tab=files");
        }

        private void xEditToolStripMenuItem_Click(object sender, EventArgs e)
        {
            string xEditPath = Properties.Settings.Default.xEditPath;
            if (xEditPath != "")
            {
                try
                {
                    var result = Process.Start(xEditPath);
                    if (result != null)
                    {
                        SaveSettings();
                        activityLog.WriteLog("Starting xEdit");
                        System.Windows.Forms.Application.Exit();
                    }
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                    MessageBox.Show(ex.Message);
                }
            }
            else
                MessageBox.Show("xEdit doesn't seem to be installed or path not configured.");
        }

        public class ActivityLog : IDisposable
        {
            private readonly MemoryStream memoryStream;
            private readonly StreamWriter writer;

            public ActivityLog()
            {
                memoryStream = new MemoryStream();
                writer = new StreamWriter(memoryStream, Encoding.UTF8, 1024, true);
                WriteLog("Starting log in memory");
            }

            public System.Windows.Forms.RichTextBox LogRichTextBox { get; set; } // assign externally

            public void DeleteLog()
            {
                try
                {
                    string logFilePath = System.IO.Path.Combine(string.IsNullOrEmpty(Properties.Settings.Default.LogFileDirectory)
                        ? Tools.LocalAppDataPath : Properties.Settings.Default.LogFileDirectory, "Activity Log.txt");
                    if (File.Exists(logFilePath))
                    {
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                        logFilePath,
                        UIOption.OnlyErrorDialogs,
                        RecycleOption.SendToRecycleBin
                    );
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Error deleting log file: {ex.Message}");
                }
            }

            public void Dispose()
            {
                writer?.Dispose();
                memoryStream?.Dispose();
            }

            public void LoadLog(string filePath)
            {
                try
                {
                    if (File.Exists(filePath))
                    {
                        // Clear current memory stream
                        memoryStream.SetLength(0);

                        // Copy file contents into memory
                        using (var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read))
                        {
                            fileStream.CopyTo(memoryStream);
                        }

                        // Reset position for future reads/writes
                        memoryStream.Position = memoryStream.Length;
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Error loading log file: {ex.Message}");
                }
            }

            public void PersistLog(string filePath)
            {
                try
                {
                    writer.Flush();
                    memoryStream.Position = 0;

                    using (var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write))
                    {
                        memoryStream.CopyTo(fileStream);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Error persisting log: {ex.Message}");
                }
            }

            public string ReadLog()
            {
                try
                {
                    writer.Flush();
                    memoryStream.Position = 0;
                    using (var reader = new StreamReader(memoryStream, Encoding.UTF8, true, 1024, true))
                    {
                        return reader.ReadToEnd();
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Error reading log: {ex.Message}");
                    return string.Empty;
                }
            }

            public void WriteLog(string message)
            {
                if (!log)
                    return;
                try
                {
                    // Update log row if enabled
                    if (Properties.Settings.Default.LogWindow && LogRichTextBox is not null)
                    {
                        LogRichTextBox.AppendText($"{DateTime.Now.ToString("dd MMM yyyy h:mm:ss tt")}: {message}\n");
                        LogRichTextBox.ScrollToCaret();
                    }

                    // Prepend new entry at the top (requires reordering)
                    string existing = ReadLog();
                    string newEntry = $"{DateTime.Now.ToString("dd MMM yyyy h:mm:ss tt")}: {message}\n{existing}";

                    // Reset memory stream and rewrite
                    memoryStream.SetLength(0);
                    writer.BaseStream.Position = 0;
                    writer.Write(newEntry);
                    writer.Flush();
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Error writing to log: {ex.Message}");
                }
            }
        }

        public class AppSettings
        {
            public bool EnableNotifications { get; set; }
            public int RefreshInterval { get; set; }
            public string Username { get; set; }
        }

        private void rowHighlightToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Properties.Settings.Default.RowHighlight = rowHighlightToolStripMenuItem.Checked = !rowHighlightToolStripMenuItem.Checked;
            RefreshDataGrid();
        }

        private void ResetGroupsButton()
        {
            btnGroups.Font = new System.Drawing.Font(btnGroups.Font, FontStyle.Regular);
        }

        private void btnGroups_Click(object sender, EventArgs e)
        {
            string groupName = "";
            List<string> groupList = new(), groupFilter = new();
            foreach (var itemn in Groups.groups)
                groupList.Add(itemn.name);
            groupList.Sort();
            using frmFilterGroups filterGroups = new(groupList);
            {
                if (filterGroups.ShowDialog() == DialogResult.OK)
                {
                    groupFilter = filterGroups.GetSelectedGroups();
                    foreach (DataGridViewRow row in dataGridView1.Rows)
                    {
                        groupName = row.Cells["Group"].Value as string ?? "";
                        if (groupFilter.Contains(groupName))
                            row.Visible = true;
                        else
                            row.Visible = false;
                    }
                    if (groupFilter.Count > 0)
                        btnGroups.Font = new System.Drawing.Font(btnGroups.Font, FontStyle.Bold);
                    else
                        ResetGroupsButton();
                }
            }
            if (groupList.Count == groupFilter.Count)
                ResetGroupsButton();
            else
                sbar("Group filter applied. Refresh to clear");
        }

        private void toolStripMenuDuplicateRename_Click(object sender, EventArgs e)
        {
            if (!CheckGamePath()) // Abort if game path not set
                return;

            List<string> files = new();
            if (!CheckGamePath()) // Abort if game path not set
                return;

            string directoryPath = System.IO.Path.Combine(GamePath, "Data");
            var row = dataGridView1.CurrentRow;
            string ModName = row.Cells["PluginName"].Value.ToString();
            ModName = ModName[..ModName.LastIndexOf('.')]; // Strip extension
            string ModFile = System.IO.Path.Combine(directoryPath, ModName);

            // Collect existing mod-related files
            string[] fixedExtensions = { ".esp", ".esm", " - voices_en.ba2" };
            foreach (var ext in fixedExtensions)
            {
                string fullPath = ModFile + ext;
                if (File.Exists(fullPath))
                    files.Add(fullPath);
            }

            // Handle texture files like " - textures*.ba2"
            string pattern = ModName + " - textures*.ba2";

            string[] matchedFiles = Directory.GetFiles(directoryPath, System.IO.Path.GetFileName(pattern));
            files.AddRange(matchedFiles);

            // Handle texture files like " - main*.ba2"
            pattern = ModName + " - main*.ba2";
            matchedFiles = Directory.GetFiles(directoryPath, System.IO.Path.GetFileName(pattern));
            files.AddRange(matchedFiles);

            string userInput = Interaction.InputBox("New Name:", "Duplicate Mod", ModName + " (2)");
            if (string.IsNullOrWhiteSpace(userInput) || userInput == ModName)
                return;
            userInput = System.IO.Path.GetFileNameWithoutExtension(userInput); // Remove any extension from user input

            // Copy each file
            foreach (var oldPath in files)
            {
                string extensionPart = oldPath.Substring(ModFile.Length); // Get suffix like ".esp" or " - textures01.ba2"
                string newPath = System.IO.Path.Combine(directoryPath, userInput + extensionPart);

                try
                {
                    File.Copy(oldPath, newPath);
                    activityLog.WriteLog($"Copied: {System.IO.Path.GetFileName(oldPath)} to {System.IO.Path.GetFileName(newPath)}");
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                    MessageBox.Show($"Failed to copy {oldPath} to {newPath}:\n{ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }

            SyncPlugins();
            sbar($"Mod {ModName} copied to: {userInput}");
        }

        private void testToolStripMenuItem1_Click(object sender, EventArgs e)
        {
            //activityLog.WriteLog("Nothing currently implemented");
            List<string> pluginsOnDisk = tools.GetPluginList(Game, false);
            List<string> pluginsText = File.ReadAllLines(System.IO.Path.Combine(Tools.GameAppData, "Plugins.txt")).ToList();
            //List<string> fixedFileNames = new();
            var commonPlugins = pluginsOnDisk.Intersect(pluginsText, StringComparer.OrdinalIgnoreCase);

            // 2. Remove the ones that already match perfectly
            var mismatches = commonPlugins.Except(pluginsText).ToList();

            foreach (var item in mismatches)
            {
                activityLog.WriteLog(item);
            }

            //fixedFileNames = pluginsOnDisk.Except(pluginsText);
            MessageBox.Show("Dummy");
        }

        private void sFSEPluginsEnableDisableToolStripMenuItem_Click(object sender, EventArgs e)
        {
            frmSFSEPlugins fsp = new();
            fsp.ShowDialog();
        }

        private void randomToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Properties.Settings.Default.RandomLoadScreen = randomToolStripMenuItem.Checked = !randomToolStripMenuItem.Checked;
            Properties.Settings.Default.LoadScreenSequence = false;
            sequenceToolStripMenuItem.Checked = false;
        }

        private void sequenceToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Properties.Settings.Default.LoadScreenSequence = sequenceToolStripMenuItem.Checked = !sequenceToolStripMenuItem.Checked;
            Properties.Settings.Default.RandomLoadScreen = false;
            randomToolStripMenuItem.Checked = false;
        }

        private void blockedOnlyToolStripMenuItem_Click(object sender, EventArgs e)
        {
            bool isBlocked;

            foreach (DataGridViewRow row in dataGridView1.Rows)
            {
                isBlocked = row.Cells["Blocked"].Value as bool? ?? false;
                row.Visible = isBlocked;
            }

            ResizeForm();
            sbar("Showing blocked mods only. Refresh to clear");
        }

        private void btnFindNext_Click(object sender, EventArgs e)
        {
            FindMod();
        }

        private void moveUnusedModsBackToDataDirectoryToolStripMenuItem_Click(object sender, EventArgs e)
        {
            int copyCount = 0;
            var openFolderDialog = new OpenFolderDialog
            {
                Title = "Select folder where unused mods were moved to"
            };

            var dlgResult = openFolderDialog.ShowDialog();
            if (dlgResult == false)
                return;

            // Continue if folder selected
            var sourceFiles = Directory.GetFiles(openFolderDialog.FolderName, "*.esm", System.IO.SearchOption.TopDirectoryOnly);
            var filesToCopy = sourceFiles.
                Select(fileName => System.IO.Path.GetFileName(fileName)).Except(pluginList, StringComparer.OrdinalIgnoreCase);

            if (filesToCopy.Count() == 0)
            {
                MessageBox.Show("No unused mods found in the selected folder.");
                return;
            }

            var tempForm = new frmGenericTextList("Files to copy", filesToCopy.ToList());
            tempForm.Show();

            if (MessageBox.Show("Do you want to copy these files back to the Data directory?", "Confirm Copy",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                string dataDirectory = System.IO.Path.Combine(GamePath, "Data");
                string sourceFilePath = openFolderDialog.FolderName;
                foreach (var fileName in filesToCopy)
                {
                    string destFilePath = System.IO.Path.Combine(dataDirectory, fileName);
                    try
                    {
                        if (!File.Exists(destFilePath))
                        {
                            var modFiles = Directory.GetFiles(sourceFilePath, System.IO.Path.GetFileNameWithoutExtension(fileName) + "*");
                            foreach (var modFile in modFiles)
                            {
                                tempstr = System.IO.Path.Combine(dataDirectory, System.IO.Path.GetFileName(modFile));
                                if (!File.Exists(tempstr))
                                {
                                    File.Copy(modFile, tempstr, false);
                                    activityLog.WriteLog($"Copied {modFile} back to {tempstr}.");
                                    copyCount++;
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        LogError(ex.Message);
                        MessageBox.Show(ex.Message);
                    }
                }
                sbar("Unused mods copied back to Data directory.");
                if (copyCount > 0)
                {
                    AutoUpdate = false;
                    Properties.Settings.Default.ActivateNew = false;
                    activateNewModsToolStripMenuItem.Checked = false;
                    SaveSettings();
                    MessageBox.Show($"{copyCount} files copied back. Activate new mods turned off.");
                }
            }
        }

        private void btnToggleMod_Click(object sender, EventArgs e)
        {
            EnableDisable();
        }

        private void enableAllCreationsModsOnlyToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (Tools.ConfirmAction("Do you want to continue",
                "Warning - this will alter your current load order to Creations mods only",
                MessageBoxButtons.YesNo) == DialogResult.No)
                return;

            bool ActiveOnlyStatus = ActiveOnly;
            DisableAll();
            if (ActiveOnly)
                ActiveOnlyToggle();

            for (int i = 0; i < dataGridView1.Rows.Count; i++)
            {
                if (!string.IsNullOrEmpty((string)dataGridView1.Rows[i].Cells["Version"].Value))
                    dataGridView1.Rows[i].Cells["ModEnabled"].Value = true;
            }

            if (ActiveOnlyStatus)
                ActiveOnlyToggle();
            sbar2("All Creations mods enabled");
            isModified = true;
            SavePlugins();
            activityLog.WriteLog("Creations mods enabled");
        }

        private void disableAllCreationsModsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (Tools.ConfirmAction("Do you want to continue",
        "Warning - this will alter your current load order to disable all Creations mods",
        MessageBoxButtons.YesNo) == DialogResult.No)
                return;

            bool ActiveOnlyStatus = ActiveOnly;
            if (ActiveOnly)
                ActiveOnlyToggle();

            for (int i = 0; i < dataGridView1.Rows.Count; i++)
            {
                if (!string.IsNullOrEmpty((string)dataGridView1.Rows[i].Cells["Version"].Value))
                    dataGridView1.Rows[i].Cells["ModEnabled"].Value = false;
            }

            if (ActiveOnlyStatus)
                ActiveOnlyToggle();
            sbar2("All Creations mods disabled");
            isModified = true;
            SavePlugins();
            activityLog.WriteLog("Creations mods disabled");
        }

        private void generateUpdateFilesForGameUpdateToolStripMenuItem_Click(object sender, EventArgs e)
        {
            var result = MessageBox.Show("This will generate the necessary files to update the app for the latest game update. Do you want to continue?",
                "Confirm Action - Administrative permissions required", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (result == DialogResult.Yes)
            {
                ArchivesGen(true);
                ExcludeGen(true);
                MessageBox.Show("Restart the app without admin permission for normal use", "Update Complete",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void githubAllReleasesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.OpenUrl("https://github.com/hst12/Starfield-Creations-Mod-Manager-and-Catalog-Fixer/releases");
        }

        private void screenshotsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.OpenDirectory(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "My Games", GameName, "Data\\Textures\\Photos"));
        }

        private void undoRowMoveToolStripMenuItem_Click(object sender, EventArgs e)
        {
            UndoLastAction();
        }

        private void creationsUpdateToolStripMenuItem_Click(object sender, EventArgs e)
        {
            CreationsUpdateStart();
            creationsUpdateToolStripMenuItem.Checked = !creationsUpdateToolStripMenuItem.Checked;
        }

        private void mergeModsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (ActiveOnly)
            {
                MessageBox.Show("Please disable Active Only filter to merge mods.", "Merge Mods - Active Only enabled",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (dataGridView1.SelectedRows.Count < 2) // Must selecte 2 or more mods to merge
            {
                MessageBox.Show("Please select 2 or more mods to merge.", $"Merge Mods - {dataGridView1.SelectedRows.Count} selected",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!File.Exists(System.IO.Path.Combine(frmLoadOrder.GamePath, @"Tools\Archive2", "Archive2.exe"))) // Check if Archive2.exe exists
            {
                MessageBox.Show("Install the Creation Kit.", "Archive2.exe not found", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            var selectedModNames = dataGridView1.SelectedRows
                .Cast<DataGridViewRow>()
                .OrderBy(r => r.Index) // sort by row index
                .Select(r => ((string)r.Cells["PluginName"].Value)
                 .Substring(0, ((string)r.Cells["PluginName"].Value).Length - 4)) // strip ".esm"
                .ToList();

            frmGenericTextList adjustMods = new("Mods selected for merge", selectedModNames);
            adjustMods.ShowDialog();
            if (returnStatus == 0) // User cancelled at confirmation dialog
                return;
            if (Tools.ConfirmAction(
                @"
Merging mods will extract the selected mods, then combine them into one mod.

This function combines ALL loose files found in your game's Documents directory and optionally deletes them.
DO NOT PROCEED IF YOU DON'T WANT THIS TO HAPPEN.

The original files will be left in place but disabled in the load order.

This function is only meant to be used on mods with empty .esm files",
                "Merge Mods - Read the warning below before proceeding.",
                MessageBoxButtons.YesNo) == DialogResult.No)
                return;

            string cmdLine = "";
            string archive2Path = System.IO.Path.Combine(GamePath, "Tools", "Archive2", "Archive2.exe");
            string workingDirectory = $"{GamePath}\\Data";
            string extactDirectory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hstCMMExtract");

            CleanUpTempFiles(extactDirectory);

            foreach (var modName in selectedModNames)
            {
                foreach (var archiveName in Directory.GetFiles(workingDirectory, modName + "*.ba2"))
                {
                    cmdLine = $"\"{archiveName}\" -extract=\"{extactDirectory}\"";
                    activityLog.WriteLog($"{cmdLine}");

                    ProcessStartInfo startInfo = new()
                    {
                        FileName = archive2Path,
                        Arguments = cmdLine,
                        WorkingDirectory = workingDirectory
                    };

                    using (Process process = Process.Start(startInfo))
                    {
                        process.WaitForExit();
                        //process.Start();
                    }
                }
            }
            // Move extracted files to Documents folder
            string destDirectory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", GameName, "Data");
            tools.CopyDirectory(extactDirectory, destDirectory);
            CleanUpTempFiles(extactDirectory);

            // Disable original mods
            foreach (var modName in selectedModNames)
            {
                foreach (DataGridViewRow row in dataGridView1.Rows)
                {
                    string pluginName = row.Cells["PluginName"].Value as string ?? "";
                    if (pluginName.StartsWith(modName, StringComparison.OrdinalIgnoreCase))
                    {
                        row.Cells["ModEnabled"].Value = false;
                        activityLog.WriteLog($"Disabled {pluginName} after merge");
                    }
                }
            }
            SavePlugins();
            ConvertLooseFiles(useDocuments: true); // Use temp directory for conversion
            SyncPlugins();
            if (AutoSort)
                RunLOOT(true);

            return;

            // Local function to clean up temp files
            static void CleanUpTempFiles(string extactDirectory)
            {
                if (Directory.Exists(extactDirectory))
                {
                    try { Directory.Delete(extactDirectory, true); }
                    catch (Exception ex)
                    {
                        MessageBox.Show("Unable to clear extract directory " + ex.Message);
                    }
                }
            }
        }

        private void iNaraToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.OpenUrl($"https://inara.cz/{GameName.ToLower()}");
        }

        private int SetCurrentIndex()
        {
            currentIndex = dataGridView1.CurrentRow?.Index ?? -1; // Store the current row index
            return currentIndex;
        }

        private void GetPreviousIndex()
        {
            if (currentIndex >= 0 && currentIndex < dataGridView1.Rows.Count) // Go back to the previously selected row
            {
                bool activeStatus = ActiveOnly;
                if (ActiveOnly)
                    ActiveOnlyToggle();
                dataGridView1.CurrentCell = dataGridView1.Rows[currentIndex].Cells[1];
                dataGridView1.Rows[currentIndex].Selected = true;
                if (activeStatus)
                    ActiveOnlyToggle();
                dataGridView1.Focus();
            }
        }

        private bool BlockedCheck()
        {
            if (Tools.BlockedMods().Contains((string)dataGridView1.CurrentRow.Cells["PluginName"].Value))
            {
                sbar("Mod is blocked");
                MessageBox.Show("Blocked Mod - Unblock the mod to enable it", "This mod is blocked.", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                dataGridView1.CancelEdit();
                dataGridView1.CurrentRow.Cells["ModEnabled"].Value = false;
                dataGridView1.RefreshEdit();
                return false;
            }
            else
                return true;
        }

        private void EnableDisableInProfiles(bool addRemove) // false to disable, true to enable
        {
            if (ActiveOnly && dataGridView1.SelectedRows.Count > 1)
            {
                MessageBox.Show("Please disable Active Only filter to use this feature",
                    "Mods may be disabled or enabled unintentionally");
                return;
            }
            List<string> profiles = new();

            if (cmbProfile.Items.Count == 0 || cmbProfile.SelectedItem is null)
            {
                MessageBox.Show("No valid profiles found");
                return;
            }

            if (addRemove)
                if (!BlockedCheck())
                    return;

            SetCurrentIndex();

            foreach (var item in cmbProfile.Items)
            {
                if (item.ToString() != "No Mods.txt")
                    profiles.Add(item.ToString());
            }

            string ModName = string.Empty;
            foreach (DataGridViewRow selectedRow in dataGridView1.SelectedRows)
            {
                try
                {
                    if (selectedRow.Cells["PluginName"].Value != null) // Ensure the cell value is not null
                    {
                        ModName = selectedRow.Cells["PluginName"].Value.ToString();
                        List<string> fileContents = new();
                        string filePath;

                        if (Directory.Exists(Properties.Settings.Default.ProfileFolder) && dataGridView1.SelectedCells.Count > 0)
                        {
                            foreach (var item in profiles)
                            {
                                filePath = System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName, item.ToString());
                                fileContents = File.ReadAllLines(filePath).ToList();
                                fileContents.Remove(ModName);
                                fileContents.Remove("*" + ModName);
                                if (addRemove)
                                {
                                    fileContents.Add("*" + ModName); // Add the mod back with the * to enable
                                    activityLog.WriteLog("Enabled " + ModName + " in " + item.ToString() + " profile.");
                                }
                                else
                                {
                                    fileContents.Add(ModName); // Add the mod back without the * to disable.
                                    activityLog.WriteLog("Disabled " + ModName + " in " + item.ToString() + " profile.");
                                }
                                fileContents = fileContents.Distinct().ToList(); // Avoid adding a duplicate
                                File.WriteAllLines(System.IO.Path.Combine(Properties.Settings.Default.ProfileFolder, GameName, item.ToString()), fileContents);
                            }
                        }
                        else
                            return;
                    }
                }
                catch (Exception ex)
                {
                    LogError(ex.Message);
                }
            }

            if (Tools.ConfirmAction("Run update/sort on all profiles", "Recommended - Update All Profiles?",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                UpdateAllProfiles();
            else
                RefreshDataGrid();

            GetPreviousIndex();
        }

        private void toolStripMenuAddToProfile_Click(object sender, EventArgs e)
        {
            EnableDisableInProfiles(true); // Enable
        }

        private void toolStripMenuRemoveFromAllProfiles_Click(object sender, EventArgs e)
        {
            EnableDisableInProfiles(false); // Disable
        }

        private void chkFindFiltered_CheckedChanged(object sender, EventArgs e)
        {
            Properties.Settings.Default.FindActiveOnly = chkFindFiltered.Checked;
            if (!ActiveOnly && chkFindFiltered.Checked)
                ActiveOnlyToggle();
            dataGridView1.Focus();
        }

        private void DebugLog(string message)
        {
            activityLog.WriteLog(message);
        }

        private void extractModToolStripMenuItem_Click(object sender, EventArgs e)
        {
            if (!File.Exists(System.IO.Path.Combine(frmLoadOrder.GamePath, @"Tools\Archive2", "Archive2.exe"))) // Check if Archive2.exe exists
            {
                MessageBox.Show("Install the Creation Kit.", "Archive2.exe not found", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (Tools.ConfirmAction("This action will extract the selected mod archives to the Documents directory and overwrite any existing files",
                "Warning",
                MessageBoxButtons.YesNo, MessageBoxIcon.Hand) != DialogResult.Yes)
                return;

            string selectedModName = System.IO.Path.GetFileNameWithoutExtension(dataGridView1.SelectedCells[2].Value.ToString());
            string cmdLine = "";
            string archive2Path = System.IO.Path.Combine(GamePath, "Tools", "Archive2", "Archive2.exe");
            string workingDirectory = $"{GamePath}\\Data";
            string extactDirectory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hstCMMExtract");

            CleanUpTempFiles(extactDirectory);

            foreach (var archiveName in Directory.GetFiles(workingDirectory, selectedModName + "*.ba2"))
            {
                cmdLine = $"\"{archiveName}\" -extract=\"{extactDirectory}\"";
                activityLog.WriteLog($"{cmdLine}");

                ProcessStartInfo startInfo = new()
                {
                    FileName = archive2Path,
                    Arguments = cmdLine,
                    WorkingDirectory = workingDirectory
                };

                using (Process process = Process.Start(startInfo))
                {
                    process.WaitForExit();
                    //process.Start();
                }
            }

            // Move extracted files to Documents folder
            string destDirectory = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", GameName, "Data");
            tools.CopyDirectory(extactDirectory, destDirectory);
            CleanUpTempFiles(extactDirectory);

            // Local function to clean up temp files
            static void CleanUpTempFiles(string extactDirectory)
            {
                if (Directory.Exists(extactDirectory))
                {
                    try { Directory.Delete(extactDirectory, true); }
                    catch (Exception ex)
                    {
                        MessageBox.Show("Unable to clear extract directory " + ex.Message);
                    }
                }
            }
            Tools.OpenDirectory(destDirectory);
        }

        private void chkShowOnly_CheckedChanged(object sender, EventArgs e)
        {
            if (string.IsNullOrEmpty(txtSearchBox.Text))
            {
                chkShowOnly.Checked = false;
                return;
            }
            if (chkShowOnly.Checked)
            {
                string modName = "";
                List<string> modList = new(), modFilter = new();

                foreach (DataGridViewRow row in dataGridView1.Rows)
                {
                    modName = row.Cells["PluginName"].Value as string ?? "";
                    if (modName.Contains(txtSearchBox.Text, StringComparison.OrdinalIgnoreCase))
                        row.Visible = true;
                    else
                        row.Visible = false;
                }
                sbar("Mod filter applied.");
            }
            else
                RefreshDatagrid();
        }

        private void profileManagementToolStripMenuItem_Click(object sender, EventArgs e)
        {
            returnStatus = 0;
            frmProfiles fp = new frmProfiles();
            fp.ShowDialog();
            if (returnStatus != 0)
                RefreshDatagrid();
        }

        private void editConsoleHotkeys_Click(object sender, EventArgs e)
        {
            tempstr = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "My Games", GameName, $"{GameName}Console.ini");
            if (File.Exists(tempstr))
                Tools.OpenFile(tempstr);
        }

        private void gameDirectoryToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.OpenDirectory(GamePath);
        }
        private void CopyModFileName()
        {
            if (dataGridView1.CurrentRow is not null)
            {
                sbar($"{dataGridView1.CurrentRow.Cells["PluginName"].Value.ToString()} copied to clipboard");
                Clipboard.SetText(dataGridView1.SelectedCells[2].Value.ToString());
            }

        }
        private void copyModFilenameToolStripMenuItem_Click(object sender, EventArgs e)
        {
            CopyModFileName();
        }

        private void ShowKeyMap()
        {
            frmKeymap fkm = new();
            fkm.Show();
        }

        private void keymapToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ShowKeyMap();
        }

        private void updateAndSortToolStripMenuItem_Click(object sender, EventArgs e)
        {
            UpdateSort();
        }

        private void lastModifiedToolStripMenuItem_Click(object sender, EventArgs e)
        {
            lastModifiedToolStripMenuItem.Checked = !lastModifiedToolStripMenuItem.Checked;
            Properties.Settings.Default.LastModified = lastModifiedToolStripMenuItem.Checked;
            dataGridView1.Columns["LastModified"].Visible = lastModifiedToolStripMenuItem.Checked;

            if (!modStatsToolStripMenuItem.Checked)
                ToggleModStats();
            else
                RefreshDatagrid();
        }

        private void generateBothExcludeFilesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ArchivesGen();
            ExcludeGen();
        }

        private void findToolStripMenuItem_Click(object sender, EventArgs e)
        {
            txtSearchBox.Focus();
        }

        private void ResizeProfileCombobox()
        {
            ComboBox senderComboBox = cmbProfile;
            int width = senderComboBox.DropDownWidth;
            Graphics g = senderComboBox.CreateGraphics();
            Font font = senderComboBox.Font;
            int vertScrollBarWidth =
                (senderComboBox.Items.Count > senderComboBox.MaxDropDownItems)
                ? SystemInformation.VerticalScrollBarWidth : 0;

            int newWidth;
            foreach (string s in senderComboBox.Items)
            {
                newWidth = (int)g.MeasureString(s, font).Width
                    + vertScrollBarWidth;
                if (width < newWidth)
                {
                    width = newWidth;
                }
            }
            senderComboBox.DropDownWidth = width;
            if (compactViewToolStripMenuItem.Checked || !buttonsToolStripMenuItem.Checked)
                senderComboBox.Width = dropDownWidth; // Adjust the combox width as well.
            else
                senderComboBox.Width = width;
        }

        private void cmbProfile_DropDown(object sender, EventArgs e)
        {
            ResizeProfileCombobox();
        }

        private void ToggleStatusStrip(bool OnOffState)
        {
            statusStrip1.Visible = statusStripToolStripMenuItem.Checked = Properties.Settings.Default.StatusStrip
                = OnOffState;
        }

        private void statusStripToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ToggleStatusStrip(!statusStripToolStripMenuItem.Checked);
        }

        private void ToggleButtons(bool OnOffState)
        {
            btnUp.Visible = OnOffState;
            btnDown.Visible = OnOffState;
            btnTop.Visible = OnOffState;
            btnBottom.Visible = OnOffState;
            btnToggleMod.Visible = OnOffState;
            buttonsToolStripMenuItem.Checked = OnOffState;
        }

        private void CompactColumns()
        {
            HideAllColumns();
            var enableItems = new[]
            {
                    ("Group", toolStripMenuGroup),
                    ("Description", toolStripMenuDescription)
                };
            var disableItems = new[]
            {
                    ("TimeStamp", timeStampToolStripMenuItem),
                    ("Achievements", toolStripMenuAchievements),
                    ("CreationsID", toolStripMenuCreationsID),
                    ("Files", toolStripMenuFiles),
                    ("Index", toolStripMenuIndex),
                    ("FileSize", toolStripMenuFileSize),
                    ("URL", uRLToolStripMenuItem),
                    ("Version", toolStripMenuVersion),
                    ("AuthorVersion", toolStripMenuAuthorVersion),
                    ("Blocked", blockedToolStripMenuItem)
                };

            foreach (var (columnName, menuItem) in enableItems)
            {
                SetColumnVisibility(true, menuItem, dataGridView1.Columns[columnName]);
                Properties.Settings.Default[columnName] = true;
            }

            foreach (var (columnName, menuItem) in disableItems)
            {
                SetColumnVisibility(false, menuItem, dataGridView1.Columns[columnName]);
                Properties.Settings.Default[columnName] = false;
            }

        }

        private void CompactView()
        {
            ToggleStatusStrip(!compactViewToolStripMenuItem.Checked);
            if (modStatsToolStripMenuItem.Checked)
                ToggleModStats();
            if (logWindowToolStripMenuItem.Checked)
            {
                logWindowToolStripMenuItem.Checked = !logWindowToolStripMenuItem.Checked;
                Properties.Settings.Default.LogWindow = logWindowToolStripMenuItem.Checked;
                ToggleLogWindow();
            }
            // Hide Date, Version and Blocked Columns

            if (compactViewToolStripMenuItem.Checked)
            {
                CompactColumns();
                ToggleButtons(false);
                cmbProfile.DropDownWidth = dropDownWidth;
                if (timer2.Enabled)
                    ToggleTime();
                RefreshDataGrid();
            }
            else
            {
                ShowRecommendedColumns();
                ToggleButtons(true);
                if (log)
                {
                    Properties.Settings.Default.LogWindow = logWindowToolStripMenuItem.Checked = true;
                    SetupLogRow();
                    ToggleTime();
                    ResizeForm();
                }
            }
        }

        private void compactViewToolStripMenuItem_Click(object sender, EventArgs e)
        {
            compactViewToolStripMenuItem.Checked = Properties.Settings.Default.CompactView
                = !compactViewToolStripMenuItem.Checked;
            CompactView();
        }

        private void resetAllGameSettingsAndSetToolsMenuDefaultsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ResetEverything(true);
            EnableAllSettings(true);
            ShowRecommendedColumns();
        }

        private void compactToolStripMenuItem_Click(object sender, EventArgs e)
        {
            CompactColumns();
            ResizeForm();
        }

        private void FullScreen()
        {
            if (Properties.Settings.Default.FullScreen)
            {
                this.FormBorderStyle = FormBorderStyle.None;
                this.WindowState = FormWindowState.Maximized;
            }
            else
            {
                this.WindowState = FormWindowState.Normal;
                this.FormBorderStyle = FormBorderStyle.Sizable;
                ResizeForm();
            }
        }

        private void fullScreenToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Properties.Settings.Default.FullScreen = fullScreenToolStripMenuItem.Checked = !fullScreenToolStripMenuItem.Checked;
            FullScreen();
        }

        private void createEmptyESMToolStripMenuItem_Click(object sender, EventArgs e)
        {
            string esm = Interaction.InputBox("ESM Name:", "Create ESM");
            if (!string.IsNullOrEmpty(esm))
                File.Copy(Path.Combine(Tools.CommonFolder, "dummy.esm"), Path.Combine(frmLoadOrder.GamePath, "Data", esm + ".esm"));
        }

        private void lOOTDebugLogToolStripMenuItem_Click(object sender, EventArgs e)
        {
            Tools.OpenFile(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                $"LOOT\\LOOTDebugLog.txt"));
        }

        private void buttonsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            // Properties.Settings.Default.FullScreen = fullScreenToolStripMenuItem.Checked = !fullScreenToolStripMenuItem.Checked;
            Properties.Settings.Default.Buttons = buttonsToolStripMenuItem.Checked = !buttonsToolStripMenuItem.Checked;
            ToggleButtons(buttonsToolStripMenuItem.Checked);
            ResizeForm();
        }

        private void sFSELogsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            tempstr = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", GameName, "SFSE\\Logs");
            if (!Directory.Exists(tempstr))
            {
                MessageBox.Show("SFSE logs directory not found.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            Tools.OpenDirectory(tempstr);
        }

        private void openToolStripButton_Click(object sender, EventArgs e)
        {
            Tools.OpenDirectory(System.IO.Path.Combine(GamePath, "Data"));
        }

        private void saveToolStripButton_Click(object sender, EventArgs e)
        {
            SavePlugins();
            dataGridView1.Focus();
        }

        private void copyToolStripButton_Click(object sender, EventArgs e)
        {
            CopyModFileName();
        }

        private void helpToolStripButton_Click(object sender, EventArgs e)
        {
            Tools.ShowAbout();
        }

        private void showToolbarToolStripMenuItem_Click(object sender, EventArgs e)
        {
            toolStrip1.Visible = !toolStrip1.Visible;
            showToolStripToolStripMenuItem.Checked = toolStrip1.Visible;
            Properties.Settings.Default.ToolBar = showToolStripToolStripMenuItem.Checked;
            ResizeForm();
        }

        private void printToolStripButton_Click(object sender, EventArgs e)
        {
            Tools.OpenDirectory(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "My Games", GameName, "Data\\Textures\\Photos"));
        }

        private void newToolStripButton_Click(object sender, EventArgs e)
        {
            InstallMod();
        }

        private void toolStripRun_Click(object sender, EventArgs e)
        {
            RunGame();
        }

        private void toolStripExit_Click(object sender, EventArgs e)
        {
            System.Windows.Forms.Application.Exit();
        }

        private void toolStripUpdate_Click(object sender, EventArgs e)
        {
            DoUpdate();
        }

        private void toolStripSort_Click(object sender, EventArgs e)
        {
            RunLOOT(true);
            dataGridView1.Focus();
        }

        private void toolStripRefresh_Click(object sender, EventArgs e)
        {
            RefreshDatagrid();
        }
    }
}