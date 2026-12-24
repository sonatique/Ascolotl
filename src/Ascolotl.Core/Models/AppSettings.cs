namespace Ascolotl.Core.Models;

public sealed class AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.System;

    /// <summary>Interface language code ("en", "fr", "de"); "" follows the system.</summary>
    public string Language { get; set; } = "";
    public bool ShowTitleAndToc { get; set; }
    public bool SyncScrolling { get; set; } = true;
    /// <summary>Misspellings marked in the editors.</summary>
    public bool CheckSpelling { get; set; } = true;

    /// <summary>All but the paragraph at work is dimmed.</summary>
    public bool FocusMode { get; set; }

    /// <summary>The caret's line stays in the middle of the view.</summary>
    public bool TypewriterMode { get; set; }

    /// <summary>Save dirty files to disk on each autosave tick, not only a recovery copy.</summary>
    public bool AutoSave { get; set; }

    public int AutoSaveIntervalSeconds { get; set; } = 30;
    public bool ShowOutlinePane { get; set; } = true;

    /// <summary>The problems list below the outline, shown by default.</summary>
    public bool ShowProblemsPane { get; set; } = true;

    /// <summary>The problems list's height; 0 keeps the default of about five rows.</summary>
    public double ProblemsPaneHeight { get; set; }

    /// <summary>The spelling list below the problems, shown by default.</summary>
    public bool ShowSpellingPane { get; set; } = true;

    /// <summary>The spelling list's height; 0 keeps the default of about five rows.</summary>
    public double SpellingPaneHeight { get; set; }

    /// <summary>Which problems the panel lists: all, errors only or warnings only.</summary>
    public DiagnosticFilter ProblemsFilter { get; set; }

    /// <summary>Folders left expanded in the Files tree.</summary>
    public List<string> ExpandedProjectFolders { get; set; } = [];

    public double SidebarWidth { get; set; } = 220;
    public bool HamburgerMenu { get; set; } = true;

    /// <summary>asciidoctor-pdf YAML theme for PDF export; null = built-in look.</summary>
    public string? StylePath { get; set; }
    /// <summary>How PDF exports derive their Title metadata from the document title.</summary>
    public PdfTitleRule PdfTitleRule { get; set; } = PdfTitleRule.UpToFirstColon;
    /// <summary>Show the PDF title for editing before each PDF export.</summary>
    public bool AskPdfTitle { get; set; }

    /// <summary>Export PDFs as tagged PDF/UA-1.</summary>
    public bool AccessiblePdf { get; set; }

    /// <summary>How diagram blocks are drawn; off unless the user chooses local tools or Kroki.</summary>
    public DiagramMode Diagrams { get; set; } = DiagramMode.Off;
    /// <summary>The Kroki server used when <see cref="Diagrams"/> is Kroki (only set in the settings file).</summary>
    public string KrokiServer { get; set; } = Services.Diagrams.DefaultKrokiServer;
    public List<string> RecentFiles { get; set; } = [];

    /// <summary>GitHub builds ask GitHub once a day whether a newer release is out (on unless switched off
    /// in the About box); the Store build never does.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>When the last update check was sent (UTC): at most one goes out a day.</summary>
    public DateTime? LastUpdateCheck { get; set; }
    /// <summary>The latest release's tag as GitHub last named it ("v1.0.1"), or null.</summary>
    public string? LatestRelease { get; set; }

    /// <summary>Project workspace folder to reopen on launch, or null.</summary>
    public string? ProjectFolderPath { get; set; }

    /// <summary>Named export configurations (single-source publishing).</summary>
    public List<ExportProfile> ExportProfiles { get; set; } = [];
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 800;
    public double WindowX { get; set; } = 100;
    public double WindowY { get; set; } = 100;
    public bool WindowMaximized { get; set; }
}
