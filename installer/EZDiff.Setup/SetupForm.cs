// Copyright (c) 2026 Andrew Woodhouse.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Drawing;
using System.IO.Compression;
using System.Reflection;

namespace EZDiff.Setup;

internal sealed class SetupForm : Form
{
    private readonly List<IDisposable> _ownedResources = [];
    private readonly TextBox _installDirTextBox;
    private readonly CheckBox _installSamplesCheckBox;
    private readonly CheckBox _launchAfterCheckBox;
    private readonly CheckBox _acceptLicenseCheckBox;
    private readonly ProgressBar _progressBar;
    private readonly Label _statusLabel;
    private readonly Button _browseButton;
    private readonly Button _installButton;
    private readonly Button _closeButton;
    private bool _installed;

    public SetupForm()
    {
        Text = "EZDiff 1.0.0 Setup";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = true;
        ClientSize = new Size(560, 460);
        BackColor = Color.FromArgb(248, 249, 251);
        Font = Track(new Font("Segoe UI", 9.5f, FontStyle.Regular));

        Icon? embeddedIcon = LoadEmbeddedIcon();
        Bitmap? headerBitmap = null;
        if (embeddedIcon is not null)
        {
            Track(embeddedIcon);
            Icon = embeddedIcon;
            headerBitmap = Track(embeddedIcon.ToBitmap());
        }

        // Header Banner
        Panel headerPanel = new()
        {
            Dock = DockStyle.Top,
            Height = 88,
            BackColor = Color.White,
            Padding = new Padding(20, 14, 20, 14)
        };

        PictureBox iconBox = new()
        {
            Size = new Size(56, 56),
            Location = new Point(20, 16),
            SizeMode = PictureBoxSizeMode.Zoom,
            Image = headerBitmap
        };

        Label titleLabel = new()
        {
            Text = "EZDiff Setup",
            Font = Track(new Font("Segoe UI Semibold", 15f)),
            ForeColor = Color.FromArgb(24, 24, 28),
            AutoSize = true,
            Location = new Point(88, 16)
        };

        Label subtitleLabel = new()
        {
            Text = "Version 1.0.0 · Copyright © 2026 Andrew Woodhouse · MIT License",
            Font = Track(new Font("Segoe UI", 9f)),
            ForeColor = Color.FromArgb(96, 102, 112),
            AutoSize = true,
            Location = new Point(90, 48)
        };

        Panel headerDivider = new()
        {
            Dock = DockStyle.Bottom,
            Height = 1,
            BackColor = Color.FromArgb(224, 228, 234)
        };

        headerPanel.Controls.Add(iconBox);
        headerPanel.Controls.Add(titleLabel);
        headerPanel.Controls.Add(subtitleLabel);
        headerPanel.Controls.Add(headerDivider);
        Controls.Add(headerPanel);

        Font sectionFont = Track(new Font("Segoe UI Semibold", 9.5f));

        // Destination Folder
        Label dirLabel = new()
        {
            Text = "Install location:",
            Font = sectionFont,
            AutoSize = true,
            Location = new Point(24, 108)
        };
        Controls.Add(dirLabel);

        string defaultDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "EZDiff");

        _installDirTextBox = new TextBox
        {
            Text = defaultDir,
            Location = new Point(24, 132),
            Width = 420
        };
        Controls.Add(_installDirTextBox);

        _browseButton = new Button
        {
            Text = "Browse…",
            Location = new Point(452, 130),
            Size = new Size(84, 28),
            FlatStyle = FlatStyle.System
        };
        _browseButton.Click += BrowseButton_Click;
        Controls.Add(_browseButton);

        // License box
        Label licenseLabel = new()
        {
            Text = "MIT License:",
            Font = sectionFont,
            AutoSize = true,
            Location = new Point(24, 170)
        };
        Controls.Add(licenseLabel);

        TextBox licenseBox = new()
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Location = new Point(24, 194),
            Size = new Size(512, 100),
            BackColor = Color.White,
            Font = Track(new Font("Consolas", 8.5f)),
            Text = LoadEmbeddedLicense()
        };
        Controls.Add(licenseBox);

        _acceptLicenseCheckBox = new CheckBox
        {
            Text = "I accept the terms of the MIT License",
            Checked = true,
            AutoSize = true,
            Location = new Point(24, 304)
        };
        Controls.Add(_acceptLicenseCheckBox);

        _installSamplesCheckBox = new CheckBox
        {
            Text = "Install sample comparison files (.docx, .txt, .bin) into Samples folder",
            Checked = true,
            AutoSize = true,
            Location = new Point(24, 330)
        };
        Controls.Add(_installSamplesCheckBox);

        _launchAfterCheckBox = new CheckBox
        {
            Text = "Launch EZDiff after installation completes",
            Checked = true,
            AutoSize = true,
            Location = new Point(24, 356)
        };
        Controls.Add(_launchAfterCheckBox);

        // Progress + status
        _progressBar = new ProgressBar
        {
            Location = new Point(24, 386),
            Size = new Size(512, 16),
            Style = ProgressBarStyle.Continuous,
            Minimum = 0,
            Maximum = 100,
            Value = 0
        };
        Controls.Add(_progressBar);

        _statusLabel = new Label
        {
            Text = "Ready to install EZDiff.",
            ForeColor = Color.FromArgb(90, 96, 108),
            AutoSize = true,
            Location = new Point(24, 412)
        };
        Controls.Add(_statusLabel);

        // Buttons
        _installButton = new Button
        {
            Text = "Install",
            Location = new Point(358, 412),
            Size = new Size(88, 30),
            FlatStyle = FlatStyle.System
        };
        _installButton.Click += InstallButton_Click;
        Controls.Add(_installButton);

        _acceptLicenseCheckBox.CheckedChanged += (_, _) =>
            _installButton.Enabled = !_installed && _acceptLicenseCheckBox.Checked;

        _closeButton = new Button
        {
            Text = "Cancel",
            Location = new Point(452, 412),
            Size = new Size(84, 30),
            FlatStyle = FlatStyle.System
        };
        _closeButton.Click += (_, _) => Close();
        Controls.Add(_closeButton);

        AcceptButton = _installButton;
        CancelButton = _closeButton;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (IDisposable resource in _ownedResources)
            {
                resource.Dispose();
            }

            _ownedResources.Clear();
        }

        base.Dispose(disposing);
    }

    private T Track<T>(T resource) where T : IDisposable
    {
        _ownedResources.Add(resource);
        return resource;
    }

    private void BrowseButton_Click(object? sender, EventArgs e)
    {
        using FolderBrowserDialog dialog = new()
        {
            Description = "Choose where to install EZDiff",
            UseDescriptionForTitle = true
        };

        string currentText = _installDirTextBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(currentText) && Directory.Exists(currentText))
        {
            dialog.InitialDirectory = currentText;
        }

        if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            _installDirTextBox.Text = dialog.SelectedPath;
        }
    }

    private async void InstallButton_Click(object? sender, EventArgs e)
    {
        string targetDir = _installDirTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            MessageBox.Show(this, "Please select an installation folder.", "EZDiff Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _installButton.Enabled = false;
        _browseButton.Enabled = false;
        _installDirTextBox.Enabled = false;
        _acceptLicenseCheckBox.Enabled = false;
        _installSamplesCheckBox.Enabled = false;
        _closeButton.Enabled = false;

        bool includeSamples = _installSamplesCheckBox.Checked;

        try
        {
            _statusLabel.Text = "Installing EZDiff…";
            string fullTargetDir = Path.GetFullPath(targetDir);
            Directory.CreateDirectory(fullTargetDir);

            await Task.Run(() => ExtractPayload(fullTargetDir, includeSamples, progress =>
            {
                try
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(() =>
                        {
                            if (!IsDisposed)
                            {
                                _progressBar.Value = Math.Clamp(progress, 0, 100);
                            }
                        });
                    }
                }
                catch (ObjectDisposedException)
                {
                }
                catch (InvalidOperationException)
                {
                }
            }));

            _progressBar.Value = 100;
            _installed = true;
            _statusLabel.Text = $"Installed successfully to {fullTargetDir}";
            _closeButton.Text = "Finish";
            _closeButton.Enabled = true;

            if (_launchAfterCheckBox.Checked)
            {
                string exePath = Path.Combine(fullTargetDir, "EZDiff.exe");
                if (File.Exists(exePath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exePath,
                        WorkingDirectory = fullTargetDir,
                        UseShellExecute = true
                    });
                }
            }
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "Installation failed.";
            _installButton.Enabled = true;
            _browseButton.Enabled = true;
            _installDirTextBox.Enabled = true;
            _acceptLicenseCheckBox.Enabled = true;
            _installSamplesCheckBox.Enabled = true;
            _closeButton.Enabled = true;
            MessageBox.Show(this, $"Unable to complete installation:\n\n{ex.Message}", "EZDiff Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void ExtractPayload(string targetDir, bool includeSamples, Action<int> reportProgress)
    {
        Assembly asm = Assembly.GetExecutingAssembly();
        using Stream? stream = asm.GetManifestResourceStream("EZDiff.Setup.payload.zip")
            ?? throw new InvalidOperationException("Embedded EZDiff installation payload was not found.");

        string fullTargetRoot = Path.GetFullPath(targetDir);
        string fullTargetRootWithSep = fullTargetRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullTargetRoot
            : fullTargetRoot + Path.DirectorySeparatorChar;

        using ZipArchive archive = new(stream, ZipArchiveMode.Read);
        int total = Math.Max(1, archive.Entries.Count);
        int done = 0;

        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            done++;
            string normalized = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (!includeSamples && normalized.StartsWith("Samples" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                reportProgress(done * 100 / total);
                continue;
            }

            string destinationPath = Path.GetFullPath(Path.Combine(fullTargetRoot, normalized));
            if (!destinationPath.StartsWith(fullTargetRootWithSep, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Refused unsafe archive entry path: {entry.FullName}");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destinationPath);
            }
            else
            {
                string? parent = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                entry.ExtractToFile(destinationPath, overwrite: true);
            }

            reportProgress(done * 100 / total);
        }
    }

    private static Icon? LoadEmbeddedIcon()
    {
        try
        {
            using Stream? s = Assembly.GetExecutingAssembly().GetManifestResourceStream("EZDiff.Setup.AppIcon.ico");
            return s is not null ? new Icon(s) : null;
        }
        catch
        {
            return null;
        }
    }

    private static string LoadEmbeddedLicense()
    {
        try
        {
            using Stream? s = Assembly.GetExecutingAssembly().GetManifestResourceStream("EZDiff.Setup.LICENSE");
            if (s is not null)
            {
                using StreamReader reader = new(s);
                return reader.ReadToEnd();
            }
        }
        catch
        {
        }

        return "MIT License — Copyright (c) 2026 Andrew Woodhouse.";
    }
}
