using Renamer1;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using TMDbLib.Client;
using TMDbLib.Objects.General;
using TMDbLib.Objects.Movies;
using TMDbLib.Objects.Search;
using TMDbLib.Objects.TvShows;

namespace Renamer1
{
    public partial class MainWindow : Window
    {
        // Replace with your personal API Key from themoviedb.org
        private readonly TMDbClient _tmdbClient = new("b631fa88807968f25c8ac5e1dce39734");

        public ObservableCollection<DriveItem> ConnectedDrives { get; set; } = new ObservableCollection<DriveItem>();
        public ObservableCollection<RenameItem> RenameList { get; set; } = new ObservableCollection<RenameItem>();

        private const long MinVideoSizeInBytes = 52_428_800; // 50MB size floor filter

        public MainWindow()
        {
            InitializeComponent();
            LoadDrives();
            MediaRenameGrid.ItemsSource = RenameList;
            DriveListBox.ItemsSource = ConnectedDrives;
        }

        private void LoadDrives()
        {
            ConnectedDrives.Clear();

            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                try
                {
                    // USB SSDs register as "Fixed" in Windows, while thumb drives register as "Removable"
                    if (drive.IsReady && (drive.DriveType == DriveType.Fixed || drive.DriveType == DriveType.Removable))
                    {
                        // Safety check: Dynamically find and skip your actual C:\ system drive 
                        string windowsRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System));
                        if (drive.Name.Equals(windowsRoot, StringComparison.OrdinalIgnoreCase)) continue;

                        // Calculate human-readable space formatting
                        long freeGb = drive.AvailableFreeSpace / (1024 * 1024 * 1024);

                        // Fallback name if your SSD has no custom text name label assigned
                        string label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Local Disk" : drive.VolumeLabel;

                        ConnectedDrives.Add(new DriveItem
                        {
                            Path = drive.Name,
                            DisplayName = $"{label} ({drive.Name.Replace("\\", "")}) [{freeGb} GB free]"
                        });
                    }
                }
                catch (IOException)
                {
                    // Skips transient hardware blips or locked virtual system drives
                    continue;
                }
            }
            if(ConnectedDrives.Count > 0)
            {
                DriveHeader.Text = "Found";
            }
            return;
        }

        private async void StartScan_Click(object sender, RoutedEventArgs e)
        {
            RenameList.Clear();
            List<DriveItem> selectedDrives = ConnectedDrives.Where(d => d.IsSelected).ToList();

            if (selectedDrives.Count != 0)
            {
                MessageBox.Show("Please select at least one external drive to scan.");
                return;
            }

            StatusTextBlock.Text = "Scanning external media volumes...";
            var scanTasks = selectedDrives.Select(drive => ScanDriveAsync(drive.Path)).ToList();

            await Task.WhenAll(scanTasks);
            StatusTextBlock.Text = $"Scan complete! Found {RenameList.Count} items.";
        }

        private async Task ScanDriveAsync(string drivePath)
        {
            await Task.Run(async () =>
            {
                Stack<string> stack = new Stack<string>();
                stack.Push(drivePath);

                while (stack.Count > 0)
                {
                    string currentDir = stack.Pop();
                    try
                    {
                        foreach (string file in Directory.GetFiles(currentDir))
                        {
                            string ext = Path.GetExtension(file).ToLower();
                            if (!FileFilters.VideoExtensions.Contains(ext)) continue;

                            var fileInfo = new FileInfo(file);
                            if (fileInfo.Length < MinVideoSizeInBytes) continue;

                            await ProcessVideoFileAsync(file);
                        }

                        foreach (string dir in Directory.GetDirectories(currentDir))
                        {
                            string dirName = Path.GetFileName(dir);
                            if (dirName.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) ||
                                dirName.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase)) continue;

                            stack.Push(dir);
                        }
                    }
                    catch (UnauthorizedAccessException) { continue; }
                    catch (DirectoryNotFoundException) { continue; }
                }
            });
        }

        private async Task ProcessVideoFileAsync(string filePath)
        {
            var meta = MediaParser.ParsePath(filePath);
            string cleanSuggestion = null;
            char[] badChars = [':', '\\', '/', '?', '!', '*', '|', '<', '>'];
            try
            {
                if (meta.IsTv)
                {
                    SearchContainer<SearchTv>? tvResults = await _tmdbClient.SearchTvShowAsync(meta.Title);
                    SearchTv? bestShow = tvResults.Results.FirstOrDefault();
                    if (bestShow != null)
                    {
                        TvEpisode? episodeInfo = await _tmdbClient.GetTvEpisodeAsync(bestShow.Id, meta.Season, meta.Episode);
                        string year = bestShow.FirstAirDate?.Year.ToString() ?? "0000";
                        if (episodeInfo != null)
                        {
                            cleanSuggestion = new string(
                                $"{bestShow.Name} ({year}) - S{meta.Season}E{meta.Episode} {episodeInfo.Name ?? ""} - {{tmdb-{bestShow.Id}}}{Path.GetExtension(filePath)}"
                                .Where(cs => !badChars.Contains(cs)).ToArray()
                            );

                            //cleanSuggestion = $"{bestShow.Name} ({year}) - S{meta.Season}E{meta.Episode} {episodeInfo.Name ?? ""} - {{tmdb-{bestShow.Id}}}{Path.GetExtension(filePath)}";
                        }
                        else
                        {
                            cleanSuggestion = new string(
                                $"{bestShow.Name} ({year}) - S{meta.Season}E{meta.Episode} - {{tmdb-{bestShow.Id}}}{Path.GetExtension(filePath)}"
                                .Where(cs => badChars.Contains(cs)).ToArray()
                            );
                        }
                    }
                }
                else
                {
                    SearchContainer<SearchMovie>? movieResults = await _tmdbClient.SearchMovieAsync(meta.Title);
                    SearchMovie? bestMovie = movieResults.Results.FirstOrDefault();
                    if (bestMovie != null)
                    {
                        string year = bestMovie.ReleaseDate?.Year.ToString() ?? "0000";
                        //cleanSuggestion = $"{bestMovie.Title} ({year}) {{tmdb-{bestMovie.Id}}}{Path.GetExtension(filePath)}";
                        cleanSuggestion = new string(
                            $"{bestMovie.Title} ({year}) {{tmdb-{bestMovie.Id}}}{Path.GetExtension(filePath)}"
                            .Where(c => !badChars.Contains(c)).ToArray()
                            );
                    }
                }

            }
            catch { /* Keep suggestion null if API pipeline faults */ }

            if (cleanSuggestion != null && !filePath.Contains("tmdb"))
            {
                App.Current.Dispatcher.Invoke(() =>
                {
                    RenameList.Add(new RenameItem { OriginalPath = filePath, SuggestedName = cleanSuggestion });
                });
            }
        }

        private void ExecuteRename_Click(object sender, RoutedEventArgs e)
        {
            int successCount = 0;
            List<RenameItem> itemsToRename = RenameList.Where(item => item.IsChecked).ToList();

            foreach (RenameItem item in itemsToRename)
            {
                try
                {
                    string? directory = Path.GetDirectoryName(item.OriginalPath);
                    string destination = Path.Combine(directory, item.FinalName);

                    if (!File.Exists(destination))
                    {
                        File.Move(item.OriginalPath, destination);
                        successCount++;
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Error renaming file:\n{item.OriginalPath}\n\nReason: {ex.Message}");
                }
            }

            MessageBox.Show($"Successfully renamed {successCount} files!");
            LoadDrives(); // Refresh details
            RenameList.Clear();
        }
    }

    public static class FileFilters
    {
        public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mkv", ".mp4", ".avi", ".m4v", ".mov", ".wmv"
        };
    }

    public static class MediaParser
    {
        public static (string Title, int Season, int Episode, bool IsTv) ParsePath(string filePath)
        {
            string fileName = Path.GetFileNameWithoutExtension(filePath);
            string? parentDir = Path.GetFileName(Path.GetDirectoryName(filePath));

            // Extract TV markers (S01E02, 1x04)
            Match? tvMatch = Regex.Match(fileName, @"[sS](?<season>\d+)[eE](?<ep>\d+)|(?<season>\d+)x(?<ep>\d+)");
            if (tvMatch.Success)
            {
                int season = int.Parse(tvMatch.Groups["season"].Value);
                int ep = int.Parse(tvMatch.Groups["ep"].Value);
                string cleanTitle = CleanString(Regex.Split(fileName, @"[sS]\d+[eE]\d+|\d+x\d+").FirstOrDefault());

                if (string.IsNullOrWhiteSpace(cleanTitle)) cleanTitle = CleanString(parentDir);
                return (cleanTitle, season, ep, true);
            }

            // Strip typical resolution and encoder tags for movie evaluation
            string movieTitle = Regex.Split(fileName, @"\b(1080p|720p|2160p|4k|Bluray|x264|x265|HEVC)\b", RegexOptions.IgnoreCase).FirstOrDefault();
            Match? yearMatch = Regex.Match(movieTitle ?? "", @"\b(19|20)\d{2}\b");
            if (yearMatch.Success)
            {
                movieTitle = movieTitle.Substring(0, yearMatch.Index);
            }

            movieTitle = CleanString(movieTitle);
            if (string.IsNullOrWhiteSpace(movieTitle)) movieTitle = CleanString(parentDir);

            return (movieTitle, 0, 0, false);
        }

        private static string CleanString(string? input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            string cleaned = Regex.Replace(input, @"[._-]", " ");
            return Regex.Replace(cleaned, @"\s+", " ").Trim().ToString();
        }
    }

    public class DriveItem
    {
        public string? Path { get; set; }
        public string? DisplayName { get; set; }
        public bool IsSelected { get; set; }
    }

    public class RenameItem : INotifyPropertyChanged
    {
        private string? _overrideName;
        private bool _isChecked = true;

        public string? OriginalPath { get; set; }
        public string? SuggestedName { get; set; }
        public bool IsChecked { get => _isChecked; set { _isChecked = value; OnPropertyChanged(); } }
        public string OverrideName { get => _overrideName; set { _overrideName = value; OnPropertyChanged(); } }
        public string? FinalName => !string.IsNullOrWhiteSpace(OverrideName) ? OverrideName : SuggestedName;

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
