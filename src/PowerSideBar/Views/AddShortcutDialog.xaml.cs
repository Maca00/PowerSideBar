using System;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PowerSideBar.Models;
using PowerSideBar.Services;

namespace PowerSideBar.Views;

public partial class AddShortcutDialog : Window
{
    private string _customIconPath = string.Empty;
    private string _executablePath = string.Empty;
    public ShortcutItem? Result { get; private set; }

    public AddShortcutDialog()
    {
        InitializeComponent();
        TxtName.Focus();
    }

    private void BtnAdd_Click(object sender, RoutedEventArgs e)
    {
        var name = TxtName.Text.Trim();
        var url = TxtUrl.Text.Trim();

        if (string.IsNullOrEmpty(name))
        {
            MessageBox.Show(Loc.T("dialog.name_required"), Loc.T("common.validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
            TxtName.Focus();
            return;
        }

        if (string.IsNullOrEmpty(_executablePath) && string.IsNullOrEmpty(url))
        {
            MessageBox.Show(Loc.T("dialog.url_required"), Loc.T("common.validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
            TxtUrl.Focus();
            return;
        }

        if (!string.IsNullOrEmpty(_executablePath) && !File.Exists(_executablePath))
        {
            MessageBox.Show(Loc.T("dialog.executable_invalid"), Loc.T("common.validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (string.IsNullOrEmpty(_executablePath))
            url = ConfigService.NormalizeUrl(url);

        Result = new ShortcutItem
        {
            Name = name,
            Url = url,
            ExecutablePath = _executablePath,
            IconPath = _customIconPath,
        };

        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void BtnBrowseExecutable_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Title = Loc.T("dialog.browse_executable"),
            Filter = "Applications|*.exe",
            CheckFileExists = true,
        };

        if (ofd.ShowDialog() != true)
            return;

        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(ofd.FileName)
                ?? throw new InvalidOperationException("The executable does not contain an extractable icon.");
            var destPath = Path.Combine(ConfigService.IconsCacheFolder, $"app_{Guid.NewGuid():N}.ico");
            using (var iconStream = File.Create(destPath))
                icon.Save(iconStream);

            TxtUrl.Clear();
            _executablePath = ofd.FileName;
            _customIconPath = destPath;
            TxtExecutable.Text = ofd.FileName;
            FaviconPreview.Source = new BitmapImage(new Uri(destPath));
            if (string.IsNullOrWhiteSpace(TxtName.Text))
                TxtName.Text = Path.GetFileNameWithoutExtension(ofd.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(string.Format(Loc.T("dialog.executable_icon_failed"), ex.Message),
                Loc.T("common.validation"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void TxtUrl_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(TxtUrl.Text) || string.IsNullOrEmpty(_executablePath))
            return;

        _executablePath = string.Empty;
        _customIconPath = string.Empty;
        TxtExecutable.Clear();
        FaviconPreview.Source = null;
    }

    private void BtnBrowseIcon_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Title = Loc.T("dialog.browse_icon"),
            Filter = "Images|*.ico;*.png;*.jpg;*.jpeg;*.bmp|All files|*.*",
        };

        if (ofd.ShowDialog() == true)
        {
            try
            {
                // Copy icon to cache so it persists even if the original is moved/deleted
                var ext = Path.GetExtension(ofd.FileName);
                var destPath = Path.Combine(ConfigService.IconsCacheFolder, $"custom_{Guid.NewGuid():N}{ext}");
                File.Copy(ofd.FileName, destPath, true);
                _customIconPath = destPath;

                FaviconPreview.Source = new BitmapImage(new Uri(_customIconPath));
            }
            catch
            {
                // Invalid image or copy failed
                _customIconPath = ofd.FileName;
            }
        }
    }
}
