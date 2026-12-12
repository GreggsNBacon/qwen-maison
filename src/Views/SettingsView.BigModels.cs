using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Maison.Services;
using Maison.Services.AirLlm;
using Maison.Services.Chat;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Maison.Views;

/// <summary>The "Big models (AirLLM)" card: install switch, model list, a try-it box and the AirLLM update controls.</summary>
public partial class SettingsView
{
    private bool _bigBusy;

    private void RefreshBig()
    {
        bool on = _c.AirLlmEnabled && AirLlm.Installed;
        BigOn.IsChecked = on;
        BigPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        BigAutoUpdate.IsChecked = _c.AirLlmAutoUpdate;
        BigVersion.Text = on ? $"AirLLM {_c.AirLlmInstalledVersion}" : "";
        foreach (ComboBoxItem it in BigCtx.Items)
            if ((string?)it.Tag == _c.AirLlmContext.ToString()) BigCtx.SelectedItem = it;
        if (BigCtx.SelectedItem is null) BigCtx.SelectedIndex = 1;
        BuildBigModels();
        _ = ShowBigRecommendationAsync();
    }

    private async Task ShowBigRecommendationAsync() =>
        BigRecommend.Visibility = AirLlm.Recommended(await SystemProbe.QueryGpuAsync()) ? Visibility.Visible : Visibility.Collapsed;

    private void BigStatus(string text) => Dispatcher.Invoke(() => BigLog.Text = text);

    private void BuildBigModels()
    {
        BigModelsList.Children.Clear();
        var repos = AirLlmCatalog.All.Select(m => m.Repo).Concat(_c.AirLlmModels).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var repo in repos)
        {
            var cat = AirLlmCatalog.Find(repo);
            bool have = _c.AirLlmModels.Contains(repo, StringComparer.OrdinalIgnoreCase);
            bool active = string.Equals(_c.AirLlmActiveModel, repo, StringComparison.OrdinalIgnoreCase);
            var row = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = cat?.Title ?? repo, FontWeight = FontWeights.SemiBold });
            text.Children.Add(new TextBlock
            {
                Text = cat is null ? repo : $"{cat.Description}  Disk: about {cat.DiskGb:N0} GB.",
                FontSize = 12.5, TextWrapping = TextWrapping.Wrap,
                Foreground = (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush"),
            });
            row.Children.Add(text);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(btns, 1);
            if (!have)
            {
                var dl = new Button { Content = "Download", IsEnabled = !_bigBusy };
                dl.Click += async (_, _) => await BigDownloadAsync(repo, cat);
                btns.Children.Add(dl);
            }
            else
            {
                var use = new Button { Content = active ? "Used in Chat ✓" : "Use in Chat", IsEnabled = !_bigBusy };
                use.Click += (_, _) =>
                {
                    _c.AirLlmActiveModel = active ? "" : repo;
                    _c.Save();
                    AirLlmSidecar.Stop();   // the next chat loads the newly picked model
                    BuildBigModels();
                    Services.Chat.ChatService.RaiseChanged();
                };
                var del = new Button { Content = "Delete", Margin = new Thickness(6, 0, 0, 0), IsEnabled = !_bigBusy };
                del.Click += async (_, _) =>
                {
                    if (!await Shell.ConfirmAsync($"Delete {cat?.Title ?? repo}?", "Its files are removed from this PC. You can download it again later.", "Delete")) return;
                    AirLlmSidecar.Stop();
                    AirLlmInstaller.DeleteModel(repo);
                    BuildBigModels();
                };
                btns.Children.Add(use);
                btns.Children.Add(del);
            }
            row.Children.Add(btns);
            BigModelsList.Children.Add(row);
        }
    }

    private async void BigOn_Click(object sender, RoutedEventArgs e)
    {
        if (_bigBusy) { BigOn.IsChecked = !(BigOn.IsChecked == true); return; }
        if (BigOn.IsChecked == true)
        {
            if (!await Shell.ConfirmAsync("Turn on big models?",
                    "maison will download about 3 GB of tools (Python and PyTorch) into its own folder. Your own Python isn't touched. " +
                    "Models are downloaded separately, one by one, and are very large.", "Turn on", "Cancel"))
            { BigOn.IsChecked = false; return; }
            _bigBusy = true; BigOn.IsEnabled = false;
            BigProgress.Visibility = Visibility.Visible; BigProgress.IsIndeterminate = true;
            try
            {
                await AirLlmInstaller.InstallAsync(BigStatus, new Progress<double>(), CancellationToken.None);
                _c.AirLlmEnabled = true; _c.Save();
                BigStatus("Big models are on. Download a model below, then press Use in Chat.");
            }
            catch (Exception ex)
            {
                BigOn.IsChecked = false;
                BigStatus("Couldn't turn on big models: " + ex.Message);
                Shell.Toast("Big models didn't install", ex.Message, ControlAppearance.Danger, SymbolRegular.ErrorCircle24);
            }
            finally { _bigBusy = false; BigOn.IsEnabled = true; BigProgress.Visibility = Visibility.Collapsed; RefreshBig(); }
        }
        else
        {
            if (!await Shell.ConfirmAsync("Turn off big models?", "The Python tools are removed. Downloaded models are kept, so turning it on again is quick.", "Turn off", "Cancel"))
            { BigOn.IsChecked = true; return; }
            AirLlmInstaller.Remove(keepModels: true);
            _c.AirLlmEnabled = false; _c.Save();
            BigStatus("");
            RefreshBig();
        }
    }

    private async Task BigDownloadAsync(string repo, BigModel? cat)
    {
        if (cat is not null)
        {
            Directory.CreateDirectory(AirLlm.ModelsDir);
            var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(AirLlm.ModelsDir))!).AvailableFreeSpace / 1e9;
            if (free < cat.DiskGb * 1.05)
            {
                BigStatus($"Not enough disk space: {cat.Title} needs about {cat.DiskGb:N0} GB and {free:N0} GB is free where models are stored.");
                return;
            }
            if (!await Shell.ConfirmAsync($"Download {cat.Title}?", $"About {cat.SizeGb:N0} GB to download and about {cat.DiskGb:N0} GB of disk once it is prepared. This can take hours.", "Download")) return;
        }
        _bigBusy = true; BuildBigModels();
        BigProgress.Visibility = Visibility.Visible; BigProgress.IsIndeterminate = true;
        try
        {
            bool ok = await AirLlmInstaller.DownloadModelAsync(repo, l => BigStatus(l), CancellationToken.None);
            BigStatus(ok ? "Downloaded. Press Use in Chat to pick it." : "The download failed (see the line above). Press Download to try again; it continues where it stopped.");
        }
        catch (Exception ex) { BigStatus("Download failed: " + ex.Message); }
        finally { _bigBusy = false; BigProgress.Visibility = Visibility.Collapsed; BuildBigModels(); }
    }

    private void BigCtx_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || BigCtx.SelectedItem is not ComboBoxItem { Tag: string t } || !int.TryParse(t, out var n)) return;
        _c.AirLlmContext = n; _c.Save();
        AirLlmSidecar.Stop();
    }

    private async void BigTry_Click(object sender, RoutedEventArgs e)
    {
        var q = BigTryBox.Text.Trim();
        if (q.Length == 0) return;
        if (_c.AirLlmActiveModel.Length == 0) { BigTryOut.Text = "Press Use in Chat on a downloaded model first."; return; }
        BigTryBtn.IsEnabled = false;
        BigTryOut.Text = "Working… the first answer after loading a model can take many minutes while it prepares its layers.";
        var sb = new StringBuilder();
        try
        {
            var url = await AirLlmSidecar.EnsureStartedAsync();
            await foreach (var ev in new OllamaChatBackend().StreamAsync(url, _c.AirLlmActiveModel,
                               [new BackendMessage("user", q, [])], CancellationToken.None))
                if (ev is ContentDelta d) { sb.Append(d.Text); BigTryOut.Text = sb.ToString(); }
            if (sb.Length == 0) BigTryOut.Text = "(no answer)";
        }
        catch (Exception ex) { BigTryOut.Text = "That didn't work: " + ex.Message + (AirLlmSidecar.LogTail is { Length: > 0 } t ? "\n" + t : ""); }
        finally { BigTryBtn.IsEnabled = true; }
    }

    private async void BigUpdate_Click(object sender, RoutedEventArgs e)
    {
        BigUpdateBtn.IsEnabled = false;
        try { BigStatus(await CheckAirLlmUpdateAsync(apply: false)); }
        finally { BigUpdateBtn.IsEnabled = true; RefreshBig(); }
    }

    /// <summary>Checks GitHub for a newer AirLLM and, when allowed (or asked), installs it. Returns a status line.</summary>
    public async Task<string> CheckAirLlmUpdateAsync(bool apply)
    {
        if (!AirLlm.Installed) return "";
        ComponentUpdate? u;
        try { u = await ComponentUpdates.CheckAsync(); }
        catch { return "Couldn't reach GitHub to check AirLLM."; }
        if (u is null) return $"AirLLM {_c.AirLlmInstalledVersion} is the latest.";
        if (!u.InTestedRange) return $"AirLLM {u.Latest} is out, but it's newer than the versions this maison was tested with, so it isn't installed automatically.";
        if (!apply && !await Shell.ConfirmAsync($"Update AirLLM to {u.Latest}?", $"You have {u.Installed}. If the new version doesn't work, maison puts the old one back.", "Update")) return $"AirLLM {u.Latest} is available.";
        _bigBusy = true;
        try
        {
            var (ok, msg) = await ComponentUpdates.ApplyAsync(u, BigStatus, CancellationToken.None);
            if (!ok) Shell.Toast("AirLLM update", msg, ControlAppearance.Caution, SymbolRegular.Warning24);
            return msg;
        }
        finally { _bigBusy = false; }
    }

    private void BigAutoUpdate_Click(object sender, RoutedEventArgs e)
    {
        _c.AirLlmAutoUpdate = BigAutoUpdate.IsChecked == true;
        _c.Save();
    }

    private async void BigRepair_Click(object sender, RoutedEventArgs e)
    {
        if (_bigBusy) return;
        _bigBusy = true; BigProgress.Visibility = Visibility.Visible; BigProgress.IsIndeterminate = true;
        try { AirLlmSidecar.Stop(); await AirLlmInstaller.InstallAsync(BigStatus, new Progress<double>(), CancellationToken.None); BigStatus("Repaired."); }
        catch (Exception ex) { BigStatus("Repair failed: " + ex.Message); }
        finally { _bigBusy = false; BigProgress.Visibility = Visibility.Collapsed; RefreshBig(); }
    }
}
