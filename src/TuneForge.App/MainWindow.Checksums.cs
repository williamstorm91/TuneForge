using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using TuneForge.Core.Identification;
using TuneForge.Core.Projects;

namespace TuneForge.App;

/// <summary>
/// The checksum readers (EDC16, MED17/EDC17, EDC15P, ME7, generic) in the main window: the badge, the status-bar ECU
/// chip and the Project tab's overview read their verdict from <see cref="ChecksumAuto"/>, and "Correct checksums now",
/// save and export correct with it when the project has no checksum blocks of its own.
/// </summary>
public partial class MainWindow
{
    private ChecksumVerdict? _verdict;
    private int _verdictTicket;
    private (Project Project, EcuIdentity Identity)? _identity;

    /// <summary>Re-reads the current version in the background; the badge, chip and overview follow when it is done.</summary>
    private void RefreshVerdict()
    {
        int ticket = ++_verdictTicket;
        if (_project == null || Current == null)
        {
            _verdict = null;
            _identity = null;
            ShowVerdict();
            return;
        }
        var project = _project;
        var image = new BinaryImage(Current.Image.ToArray());
        var original = Current == project.Original ? null : new BinaryImage(project.Original.Image.ToArray());
        bool needIdentity = _identity?.Project != project;
        if (_verdict == null) ShowVerdict(); // first time: say we are looking

        Task.Run(() =>
        {
            var verdict = ChecksumAuto.Inspect(image, original);
            EcuIdentity? identity = null;
            if (needIdentity)
            {
                try { identity = EcuIdentifier.Identify(original ?? image); }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { identity = new EcuIdentity(); }
            }
            return (verdict, identity);
        }).ContinueWith(t =>
        {
            if (ticket != _verdictTicket || t.IsFaulted || _project != project) return;
            _verdict = t.Result.verdict;
            if (t.Result.identity != null) _identity = (project, t.Result.identity);
            ShowVerdict();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Badge text for a project without checksum blocks of its own.</summary>
    private void ShowReaderBadge()
    {
        if (_verdict == null) { SetBadge("Checking checksums…", BadgeKind.Neutral); return; }
        var v = _verdict;
        if (!v.HasReader) SetBadge("No checksum reader for this ECU", BadgeKind.Warning);
        else if (v.Invalid == 0) SetBadge($"✓ {v.Name} · {v.Structures} {v.Unit} OK", BadgeKind.Good);
        else SetBadge($"✗ {v.Name} · {v.Invalid} of {v.Structures} wrong", BadgeKind.Bad);
    }

    /// <summary>
    /// The name to show for the ECU: the identifier's when it found one; otherwise the family the checksum reader
    /// recognised (EDC16, MED17/EDC17, EDC15P and ME7 are all Bosch), marked as coming from the layout.
    /// </summary>
    private (string Name, bool FromLayout) EcuName()
    {
        var id = _identity?.Identity;
        if (id is { Family.Length: > 0 }) return (id.Summary, false);
        var fromLayout = _verdict?.Engine switch
        {
            "edc16" => "Bosch EDC16",
            "medc17" => "Bosch MED17/EDC17",
            "edc15" => "Bosch EDC15P",
            "me7" => "Bosch ME7",
            "marelli" => "Magneti " + _verdict.Name, // "Magneti Marelli IAW 16F"
            _ => "",
        };
        if (fromLayout.Length > 0) return (fromLayout, true);
        return id is { Manufacturer.Length: > 0 } ? (id.Manufacturer, false) : ("", false);
    }

    private void ShowVerdict()
    {
        if (_project != null && _project.Checksums.Count == 0) ShowReaderBadge();

        // status bar chip
        if (_project == null) EcuChip.Visibility = Visibility.Collapsed;
        else
        {
            EcuChip.Visibility = Visibility.Visible;
            var (name, _) = EcuName();
            EcuChipText.Text = $"{(name.Length > 0 ? name : "ECU not identified")}  ·  {SizeText(_project.Original.Image.Length)}";
        }

        FillOverview();
    }

    private void FillOverview()
    {
        if (_project == null) return;
        var id = _identity?.Identity;
        bool known = id != null && (id.Family.Length > 0 || id.Manufacturer.Length > 0);
        var (name, fromLayout) = EcuName();
        OvEcu.Text = id == null ? "Identifying…" : name.Length > 0 ? name : "Not identified";
        OvEcuSub.Text = id == null ? "" :
            string.Join("  ·  ", new[]
            {
                SizeText(_project.Original.Image.Length),
                fromLayout ? "recognised by its checksum layout" : known ? $"confidence {id.Confidence} %" : "no known identification string in the file",
                id.PartNumbers.Count > 0 ? string.Join(", ", id.PartNumbers.Take(3)) : "",
            }.Where(s => s.Length > 0));
        OvSoftware.Text = id is { Software.Count: > 0 } ? string.Join("   ", id.Software.Take(2)) : "";
        OvSoftware.Visibility = OvSoftware.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var v = _verdict;
        string version = Current?.Name ?? "";
        if (v == null)
        {
            OvSumTitle.Text = "Checking…";
            OvSumSub.Text = "";
            OvSumDetails.ItemsSource = null;
            SetPill(OvSumPill, OvSumPillText, "…", BadgeKind.Neutral);
            OvFix.IsEnabled = false;
            return;
        }
        if (!v.HasReader)
        {
            OvSumTitle.Text = "No checksum reader for this file";
            OvSumSub.Text = "Tried EDC16, MED17/EDC17, EDC15P, ME7 and the generic detector. Define the blocks under Checksum details, or load a module for this family." +
                            (v.Note.Length > 0 ? $"  ({v.Note})" : "");
            SetPill(OvSumPill, OvSumPillText, "none", BadgeKind.Warning);
        }
        else
        {
            OvSumTitle.Text = $"{v.Name} · {v.Structures} {v.Unit}";
            OvSumSub.Text = v.Invalid == 0
                ? $"Everything \"{version}\" declares holds."
                : $"{v.Invalid} of {v.Structures} do not hold in \"{version}\". Correct them before the file goes back to the car.";
            SetPill(OvSumPill, OvSumPillText, v.Invalid == 0 ? "verified" : $"{v.Invalid} wrong", v.Invalid == 0 ? BadgeKind.Good : BadgeKind.Bad);
        }
        if (_project.Checksums.Count > 0)
            OvSumSub.Text += $"  The project also has {_project.Checksums.Count} checksum block(s) of its own; those are what save and export correct.";
        OvSumDetails.ItemsSource = v.Details;
        OvSumDetails.Visibility = v.Details.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OvFix.IsEnabled = v.HasReader && v.Invalid > 0 && !CurrentIsOriginal;
        OvFix.ToolTip = CurrentIsOriginal ? "The original is read only; select a modified version" : "Correct the checksums of this version (one undo step)";
    }

    private static void SetPill(Border pill, TextBlock text, string label, BadgeKind kind)
    {
        text.Text = label;
        (pill.Background, text.Foreground) = Theme.Badge(kind);
    }

    private static string SizeText(int bytes) =>
        bytes >= 1024 * 1024 && bytes % (1024 * 1024) == 0 ? $"{bytes / (1024 * 1024)} MB"
        : bytes >= 1024 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes} bytes";

    /// <summary>
    /// Corrects one version with the reader that recognises it. Returns how many structures were written, or -1 when
    /// no reader recognised the file. One undo step when the version has a history.
    /// </summary>
    private int CorrectWithReaders(ProjectVersion version)
    {
        if (_project == null) return -1;
        var original = version == _project.Original ? null : _project.Original.Image;
        using var step = (_histories.TryGetValue(version, out var h) ? h : null)?.Begin("Correct checksums");
        var (corrected, after) = ChecksumAuto.Fix(version.Image, original);
        return after.HasReader ? corrected : -1;
    }

    /// <summary>"Correct checksums now" for a project without blocks of its own.</summary>
    private void CorrectCurrentWithReaders()
    {
        if (_project == null || Current == null) return;
        int n = CorrectWithReaders(Current);
        StatusText.Text = n switch
        {
            < 0 => "No checksum reader recognises this file; nothing was changed.",
            0 => $"All checksums already correct ({_verdict?.Name ?? "checked"}).",
            _ => $"{n} checksum(s) corrected ({_verdict?.Name}).",
        };
        if (n > 0) OnEdited();
        else RefreshVerdict();
    }

    /// <summary>Save: every modified version is corrected with the readers.</summary>
    private void CorrectAllVersionsWithReaders()
    {
        if (_project == null) return;
        foreach (var v in _project.Versions.Skip(1)) CorrectWithReaders(v);
    }

    private void OvFix_Click(object sender, RoutedEventArgs e) => FixChecksums_Click(sender, e);

    private void EcuChip_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => ShowInfo_Click(sender, e);
}
