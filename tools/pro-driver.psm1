<#
.SYNOPSIS
Drives a running ArcGIS Pro for an agent or developer checking a SoundCharts
feature: starts Pro with the Debug add-in, finds and uses its controls
through Windows UI Automation, takes screenshots, and reads SoundCharts
state through the add-in's Debug-only agent probe.

.DESCRIPTION
Import it, then start a session:

    Import-Module ./tools/pro-driver.psm1
    Start-ProSession
    Invoke-SoundChartsProbe add-data @{ paths = @('C:\data\101AA00DS0003.000') }
    Invoke-SoundChartsProbe wait-servers
    Invoke-SoundChartsProbe wait-draw
    Save-ProScreenshot

Pro's ribbon tabs, buttons and dock panes have their DAML ids as UI
Automation ids, so Invoke-ProControl SoundCharts_AboutButton presses the
About SoundCharts button. Get-ProUiTree lists what's on screen, with ids.

The session (Pro's process id and the probe's URL) is kept in
artifacts/pro-session/session.json, so each command can run in a new
PowerShell process. Works in Windows PowerShell 5.1 and PowerShell 7.
#>

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing

if (-not ('ProDriver.Native' -as [type])) {
    # PowerShell 7.7 adds no default references when any are given, so name
    # the ones the type uses: those this runtime has (System.Drawing's
    # System.Private.Windows.* assemblies are new in .NET 9).
    $references = if ($PSVersionTable.PSEdition -eq 'Core') {
        'System.Drawing', 'System.Drawing.Common', 'System.Drawing.Primitives', 'System.Collections', 'System.Runtime',
        'System.Runtime.InteropServices', 'System.Threading', 'System.Threading.Thread', 'System.Console',
        'System.Private.Windows.Core', 'System.Private.Windows.GdiPlus' |
            Where-Object { try { [void][System.Reflection.Assembly]::Load($_); $true } catch { $false } }
    } else {
        'System.Drawing'
    }
    Add-Type -ReferencedAssemblies $references -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace ProDriver
{
    public static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();

        private const uint PW_RENDERFULLCONTENT = 2;

        static Native() { SetProcessDPIAware(); }

        public static void EnsureDpiAware() { }

        /// <summary>The process's visible top-level windows, top of the z-order first.</summary>
        public static List<IntPtr> VisibleWindows(int processId)
        {
            var windows = new List<IntPtr>();
            EnumWindows((hwnd, _) =>
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                RECT r;
                if (pid == processId && IsWindowVisible(hwnd) && GetWindowRect(hwnd, out r) && r.Right - r.Left > 4 && r.Bottom - r.Top > 4)
                {
                    windows.Add(hwnd);
                }
                return true;
            }, IntPtr.Zero);
            return windows;
        }

        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extraInfo);

        /// <summary>
        /// Clicks the mouse at a screen point after bringing Pro to the front:
        /// for controls whose UI Automation patterns don't act as a click does,
        /// such as Contents items, whose Select doesn't change Pro's selection.
        /// </summary>
        public static void Click(IntPtr mainWindow, int x, int y, bool right)
        {
            if (IsIconic(mainWindow)) { ShowWindow(mainWindow, 9); }
            SetForegroundWindow(mainWindow);
            System.Threading.Thread.Sleep(200);
            SetCursorPos(x, y);
            System.Threading.Thread.Sleep(50);
            uint down = right ? 0x0008u : 0x0002u, up = right ? 0x0010u : 0x0004u;
            mouse_event(down, 0, 0, 0, UIntPtr.Zero);
            mouse_event(up, 0, 0, 0, UIntPtr.Zero);
        }

        /// <summary>
        /// Captures the process's windows. From the screen (the default), Pro
        /// is brought to the front first, and everything shows: the DirectX
        /// map, dialogs, menus and tooltips. In the background, each window is
        /// drawn with PrintWindow and composited bottom to top, which works
        /// when other applications cover Pro, but leaves the map black.
        /// Returns the image and its screen origin.
        /// </summary>
        public static Bitmap Capture(int processId, IntPtr mainWindow, bool background, out Point origin)
        {
            if (!background && mainWindow != IntPtr.Zero)
            {
                if (IsIconic(mainWindow)) ShowWindow(mainWindow, 9);
                SetForegroundWindow(mainWindow);
                System.Threading.Thread.Sleep(400);
            }
            var windows = VisibleWindows(processId);
            if (windows.Count == 0) throw new InvalidOperationException("ArcGIS Pro has no visible window.");
            var rects = new List<RECT>();
            int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
            foreach (var w in windows)
            {
                RECT r; GetWindowRect(w, out r); rects.Add(r);
                left = Math.Min(left, r.Left); top = Math.Min(top, r.Top);
                right = Math.Max(right, r.Right); bottom = Math.Max(bottom, r.Bottom);
            }
            var image = new Bitmap(right - left, bottom - top);
            using (var g = Graphics.FromImage(image))
            {
                g.Clear(Color.Black);
                if (!background)
                {
                    g.CopyFromScreen(left, top, 0, 0, image.Size);
                    origin = new Point(left, top);
                    return image;
                }
                for (int i = windows.Count - 1; i >= 0; i--)
                {
                    var r = rects[i];
                    using (var part = new Bitmap(r.Right - r.Left, r.Bottom - r.Top))
                    {
                        using (var pg = Graphics.FromImage(part))
                        {
                            var hdc = pg.GetHdc();
                            try { PrintWindow(windows[i], hdc, PW_RENDERFULLCONTENT); }
                            finally { pg.ReleaseHdc(hdc); }
                        }
                        g.DrawImage(part, r.Left - left, r.Top - top);
                    }
                }
            }
            origin = new Point(left, top);
            return image;
        }
    }
}
'@
}
[ProDriver.Native]::EnsureDpiAware()

$script:RepoRoot = Split-Path -Parent $PSScriptRoot
$script:SessionFile = Join-Path $script:RepoRoot 'artifacts\pro-session\session.json'
$script:Ae = [System.Windows.Automation.AutomationElement]

#region Session

function Get-ProExecutable {
    $key = Get-ItemProperty -Path 'HKLM:\SOFTWARE\ESRI\ArcGISPro' -Name InstallDir -ErrorAction SilentlyContinue
    if (-not $key) {
        throw 'ArcGIS Pro is not installed: HKLM\SOFTWARE\ESRI\ArcGISPro has no InstallDir.'
    }
    $exe = Join-Path $key.InstallDir 'bin\ArcGISPro.exe'
    if (-not (Test-Path -LiteralPath $exe)) {
        throw "No ArcGISPro.exe at $exe."
    }
    return $exe
}

function Get-MSBuild {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) {
        throw "No vswhere.exe at $vswhere; install Visual Studio or its Build Tools."
    }
    $msbuild = & $vswhere -latest -prerelease -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
    if (-not $msbuild) {
        throw 'vswhere found no Visual Studio MSBuild.'
    }
    return $msbuild
}

function Get-ProSession {
    <#
    .SYNOPSIS
    Gets the running session: Pro's process id, the probe's URL and when it started.
    #>
    [CmdletBinding()]
    param()
    if (-not (Test-Path -LiteralPath $script:SessionFile)) {
        throw 'No ArcGIS Pro session. Run Start-ProSession first.'
    }
    $session = Get-Content -Raw -LiteralPath $script:SessionFile | ConvertFrom-Json
    if (-not (Get-Process -Id $session.processId -ErrorAction SilentlyContinue)) {
        throw "ArcGIS Pro (process $($session.processId)) has exited. Run Start-ProSession again."
    }
    return $session
}

function Start-ProSession {
    <#
    .SYNOPSIS
    Builds the Debug add-in, installs it, starts ArcGIS Pro with the agent probe on, and opens a blank project.

    .PARAMETER NoBuild
    Skips the build and install, and starts Pro with the add-in already installed.

    .PARAMETER NoProject
    Leaves Pro on its start page instead of choosing Start without a template.

    .PARAMETER ProbePort
    The port of the add-in's agent probe on localhost. Defaults to 47130.

    .PARAMETER TimeoutSeconds
    How long to wait for Pro to be ready. Defaults to 300.

    .PARAMETER RestoreConfigFile
    A NuGet.Config to restore with instead of the repository's, such as one
    naming a package mirror, as tools/build-server.ps1 takes.
    #>
    [CmdletBinding()]
    param(
        [switch] $NoBuild,
        [string] $RestoreConfigFile,
        [switch] $NoProject,
        [ValidateRange(1024, 65535)]
        [int] $ProbePort = 47130,
        [int] $TimeoutSeconds = 300
    )

    if (Get-Process -Name ArcGISPro -ErrorAction SilentlyContinue) {
        throw 'ArcGIS Pro is running. Close it (or Stop-ProSession) first: the session needs a Pro started with the probe on.'
    }

    $pro = Get-ProExecutable
    if (-not $NoBuild) {
        $msbuild = Get-MSBuild
        Write-Host "Building Debug with $msbuild"
        $arguments = @((Join-Path $script:RepoRoot 'EncDotNet.ArcGIS.slnx'), '/restore', '/p:Configuration=Debug', '/v:minimal', '/nologo')
        if ($RestoreConfigFile) {
            $arguments += "/p:RestoreConfigFile=$((Resolve-Path -LiteralPath $RestoreConfigFile).Path)"
        }
        $output = & $msbuild @arguments
        if ($LASTEXITCODE -ne 0) {
            $output | Select-Object -Last 40 | Write-Host
            throw "The Debug build failed (exit code $LASTEXITCODE)."
        }
        # Esri's targets also try RegisterAddIn.exe, which fails harmlessly; deploy-addin.ps1 installs instead.
        $output | Where-Object { $_ -match ': (error|warning) ' -and $_ -notmatch 'RegisterAddIn' } | Write-Host
        & (Join-Path $PSScriptRoot 'deploy-addin.ps1') -Configuration Debug
    }

    $datasets = $env:SOUNDCHARTS_S100_TEST_DATASETS
    if (-not $datasets) {
        $checkout = Join-Path $script:RepoRoot 'artifacts\s100-src\tests\datasets'
        if (Test-Path -LiteralPath $checkout) {
            $datasets = $checkout
        }
    }

    # Pro inherits these; set them for it only.
    $variables = @{
        SOUNDCHARTS_AGENT_PROBE_PORT   = "$ProbePort"
        SOUNDCHARTS_S100_TEST_DATASETS = $datasets
    }
    $saved = @{}
    foreach ($name in $variables.Keys) {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $variables[$name], 'Process')
    }
    try {
        $process = Start-Process -FilePath $pro -PassThru
    }
    finally {
        foreach ($name in $saved.Keys) {
            [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process')
        }
    }

    $probe = "http://localhost:$ProbePort/"
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $script:SessionFile) | Out-Null
    [ordered]@{
        processId = $process.Id
        probeUrl  = $probe
        datasets  = $datasets
        started   = (Get-Date).ToString('o')
    } | ConvertTo-Json | Set-Content -LiteralPath $script:SessionFile -Encoding UTF8

    Write-Host "Started ArcGIS Pro (process $($process.Id)); waiting for it to be ready."
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $ready = $false
    while (-not $ready) {
        if ($process.HasExited) {
            throw "ArcGIS Pro exited (code $($process.ExitCode)) while starting."
        }
        if ($watch.Elapsed.TotalSeconds -ge $TimeoutSeconds) {
            throw "ArcGIS Pro wasn't ready after $TimeoutSeconds s. Is the Debug add-in installed? Check Get-SoundChartsLog."
        }
        try {
            $ready = (Invoke-RestMethod -Uri "${probe}status" -TimeoutSec 5).ready
        }
        catch {
            $ready = $false
        }
        if (-not $ready) {
            Start-Sleep -Seconds 2
        }
    }

    if (-not $NoProject) {
        Invoke-ProControl -Id StartWithoutTemplate | Out-Null
        Wait-ProElement -Id NewRibbon -TimeoutSeconds 120 | Out-Null
    }

    Write-Host "ArcGIS Pro is ready after $([int]$watch.Elapsed.TotalSeconds) s; probe at $probe"
    return Get-ProSession
}

function Stop-ProSession {
    <#
    .SYNOPSIS
    Stops the session's ArcGIS Pro without saving. Its chart servers stop with it.
    #>
    [CmdletBinding()]
    param()
    if (-not (Test-Path -LiteralPath $script:SessionFile)) {
        Write-Host 'No ArcGIS Pro session.'
        return
    }
    $session = Get-Content -Raw -LiteralPath $script:SessionFile | ConvertFrom-Json
    $process = Get-Process -Id $session.processId -ErrorAction SilentlyContinue
    if ($process -and $process.ProcessName -eq 'ArcGISPro') {
        Stop-Process -Id $process.Id -Force
        # Stop-Process returns before the process has gone; wait, so a
        # Start-ProSession straight after doesn't find it still running.
        try { $process.WaitForExit(60000) | Out-Null } catch { }
        Write-Host "Stopped ArcGIS Pro (process $($process.Id))."
    }
    Remove-Item -LiteralPath $script:SessionFile -Force
}

#endregion

#region UI Automation

function Get-ProProcessId {
    if (Test-Path -LiteralPath $script:SessionFile) {
        # UI Automation's process id condition needs an Int32; the session's
        # JSON can read back as Int64.
        return [int](Get-ProSession).processId
    }
    $process = Get-Process -Name ArcGISPro -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $process) {
        throw 'ArcGIS Pro is not running.'
    }
    return $process.Id
}

function Get-ProWindowElements {
    $processId = Get-ProProcessId
    $condition = New-Object System.Windows.Automation.PropertyCondition($script:Ae::ProcessIdProperty, $processId)
    return @($script:Ae::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $condition))
}

function Get-ProWindow {
    <#
    .SYNOPSIS
    Lists ArcGIS Pro's top-level windows: the main window, and any dialog, menu or popup open now.
    #>
    [CmdletBinding()]
    param()
    # Dialogs that Pro owns, such as Add Data, are the main window's children.
    $isWindow = New-Object System.Windows.Automation.PropertyCondition($script:Ae::ControlTypeProperty, [System.Windows.Automation.ControlType]::Window)
    $windows = foreach ($top in Get-ProWindowElements) {
        $top
        $top.FindAll([System.Windows.Automation.TreeScope]::Children, $isWindow)
    }
    foreach ($window in $windows) {
        $c = $window.Current
        [pscustomobject]@{
            Name        = $c.Name
            AutomationId = $c.AutomationId
            ClassName   = $c.ClassName
            Bounds      = $c.BoundingRectangle.ToString()
        }
    }
}

function Find-ProElement {
    <#
    .SYNOPSIS
    Finds the first element, in any of Pro's windows, with an automation id or name.

    .PARAMETER Id
    The automation id: a DAML id for ribbon controls and panes, such as SoundCharts_AboutButton.

    .PARAMETER Name
    The element's name: its label or text, such as "Add SoundCharts Data".

    .PARAMETER Within
    The automation id or name of an element to search inside, such as a pane or dialog.
    #>
    [CmdletBinding()]
    param(
        [string] $Id,
        [string] $Name,
        [string] $Within
    )
    if (-not $Id -and -not $Name) {
        throw 'Give -Id or -Name.'
    }
    $property = if ($Id) { $script:Ae::AutomationIdProperty } else { $script:Ae::NameProperty }
    $value = if ($Id) { $Id } else { $Name }
    $condition = New-Object System.Windows.Automation.PropertyCondition($property, $value)

    $roots = Get-ProWindowElements
    if ($Within) {
        $scopeCondition = New-Object System.Windows.Automation.OrCondition(
            (New-Object System.Windows.Automation.PropertyCondition($script:Ae::AutomationIdProperty, $Within)),
            (New-Object System.Windows.Automation.PropertyCondition($script:Ae::NameProperty, $Within)))
        $roots = @($roots | ForEach-Object { $_.FindFirst([System.Windows.Automation.TreeScope]::Subtree, $scopeCondition) } | Where-Object { $_ })
        if ($roots.Count -eq 0) {
            throw "No element '$Within' in ArcGIS Pro."
        }
    }
    foreach ($root in $roots) {
        $found = $root.FindFirst([System.Windows.Automation.TreeScope]::Subtree, $condition)
        if ($found) {
            return $found
        }
    }
    return $null
}

function Wait-ProElement {
    <#
    .SYNOPSIS
    Waits until an element appears, such as a dialog or a pane, and returns it.
    #>
    [CmdletBinding()]
    param(
        [string] $Id,
        [string] $Name,
        [string] $Within,
        [int] $TimeoutSeconds = 30
    )
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        try {
            $element = Find-ProElement -Id $Id -Name $Name -Within $Within
        }
        catch {
            # Pro may not have its windows yet, or an element is between states.
            $element = $null
        }
        if ($element) {
            return $element
        }
        if ($watch.Elapsed.TotalSeconds -ge $TimeoutSeconds) {
            throw "No element '$Id$Name' in ArcGIS Pro after $TimeoutSeconds s."
        }
        Start-Sleep -Milliseconds 500
    }
}

function Resolve-ProElement([string] $Id, [string] $Name, [string] $Within) {
    $element = Find-ProElement -Id $Id -Name $Name -Within $Within
    if (-not $element) {
        throw "No element '$Id$Name' in ArcGIS Pro. List them with Get-ProUiTree."
    }
    return $element
}

function Get-Pattern($element, $pattern) {
    $result = $null
    if ($element.TryGetCurrentPattern($pattern, [ref] $result)) {
        return $result
    }
    return $null
}

function Invoke-ProControl {
    <#
    .SYNOPSIS
    Uses a control as a click would: invokes a button, selects a tab or list item,
    toggles a check box, or expands (or collapses) a menu or drop-down.

    .PARAMETER Expand
    Opens the control's drop-down instead of invoking it: a split button's
    Invoke runs its main action, such as SoundCharts_PaletteSplitButton's Day.

    .EXAMPLE
    Invoke-ProControl -Id SoundCharts_AboutButton

    .PARAMETER Click
    Clicks the mouse at the control's centre instead of using its UI
    Automation patterns, with Pro brought to the front. Use it where a
    pattern doesn't act as a click does: selecting a layer in Contents
    (mappingTOCItem_FeatureLayer_<name>) needs a click.

    .PARAMETER RightClick
    Right-clicks the control's centre, to open its context menu.

    .EXAMPLE
    Invoke-ProControl -Id SoundCharts_PaletteSplitButton -Expand

    .EXAMPLE
    Invoke-ProControl -Id mappingTOCItem_FeatureLayer_AidsToNavigationP -Click
    #>
    [CmdletBinding()]
    param(
        [string] $Id,
        [string] $Name,
        [string] $Within,
        [switch] $Expand,
        [switch] $Click,
        [switch] $RightClick
    )
    $element = Resolve-ProElement $Id $Name $Within
    $label = "$Id$Name"

    if ($Click -or $RightClick) {
        $bounds = $element.Current.BoundingRectangle
        if ($bounds.IsEmpty) {
            throw "$label isn't on screen; scroll it into view first."
        }
        $mainWindow = [IntPtr](Get-Process -Id (Get-ProProcessId)).MainWindowHandle
        [ProDriver.Native]::Click($mainWindow, [int]($bounds.X + $bounds.Width / 2), [int]($bounds.Y + $bounds.Height / 2), [bool]$RightClick)
        return "$(if ($RightClick) { 'Right-clicked' } else { 'Clicked' }) $label"
    }

    if ($Expand) {
        $pattern = Get-Pattern $element ([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
        if (-not $pattern) {
            throw "$label has no drop-down to expand."
        }
        $pattern.Expand()
        return "Expanded $label"
    }
    if ($pattern = Get-Pattern $element ([System.Windows.Automation.InvokePattern]::Pattern)) {
        $pattern.Invoke(); return "Invoked $label"
    }
    if ($pattern = Get-Pattern $element ([System.Windows.Automation.SelectionItemPattern]::Pattern)) {
        $pattern.Select(); return "Selected $label"
    }
    if ($pattern = Get-Pattern $element ([System.Windows.Automation.TogglePattern]::Pattern)) {
        $pattern.Toggle(); return "Toggled $label to $($pattern.Current.ToggleState)"
    }
    if ($pattern = Get-Pattern $element ([System.Windows.Automation.ExpandCollapsePattern]::Pattern)) {
        if ($pattern.Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Expanded) {
            $pattern.Collapse(); return "Collapsed $label"
        }
        $pattern.Expand(); return "Expanded $label"
    }
    throw "$label can't be invoked, selected, toggled or expanded."
}

function Set-ProValue {
    <#
    .SYNOPSIS
    Sets the text of an edit box, combo box or file dialog's file name, as typing would.
    #>
    [CmdletBinding()]
    param(
        [string] $Id,
        [string] $Name,
        [string] $Within,
        [Parameter(Mandatory)] [AllowEmptyString()] [string] $Value
    )
    $element = Resolve-ProElement $Id $Name $Within
    $pattern = Get-Pattern $element ([System.Windows.Automation.ValuePattern]::Pattern)
    if (-not $pattern) {
        throw "$Id$Name has no value to set."
    }
    $pattern.SetValue($Value)
    return "Set $Id$Name"
}

function Get-ProUiTree {
    <#
    .SYNOPSIS
    Lists Pro's UI as UI Automation sees it, one element per line: its type,
    automation id, name, and what it supports (Invoke, Toggle, Value...).

    .PARAMETER Root
    The automation id or name of the element to start from; Pro's windows by default.

    .PARAMETER Depth
    How deep to go below the root. Defaults to 6.

    .PARAMETER MaxNodes
    The most elements to list. Defaults to 400.

    .PARAMETER Filter
    Lists only elements whose id, name or class contains this text, with their paths.
    #>
    [CmdletBinding()]
    param(
        [string] $Root,
        [int] $Depth = 6,
        [int] $MaxNodes = 400,
        [string] $Filter
    )
    $roots = Get-ProWindowElements
    if ($Root) {
        $start = Find-ProElement -Id $Root
        if (-not $start) {
            $start = Resolve-ProElement '' $Root ''
        }
        $roots = @($start)
    }
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $state = @{ Count = 0; Lines = New-Object System.Collections.Generic.List[string] }

    function Describe($element) {
        $c = $element.Current
        $patterns = ($element.GetSupportedPatterns() | ForEach-Object { $_.ProgrammaticName -replace 'PatternIdentifiers\.Pattern', '' } |
            Where-Object { $_ -notin 'SynchronizedInput', 'ScrollItem', 'ItemContainer', 'VirtualizedItem', 'LegacyIAccessible' }) -join ','
        $type = $c.ControlType.ProgrammaticName -replace 'ControlType\.', ''
        $text = "$type"
        if ($c.AutomationId) { $text += " #$($c.AutomationId)" }
        if ($c.Name) { $text += " '$($c.Name)'" }
        if ($c.ClassName) { $text += " ($($c.ClassName))" }
        if ($patterns) { $text += " [$patterns]" }
        if (-not $c.IsEnabled) { $text += ' disabled' }
        return $text
    }

    function Walk($element, $level, $path) {
        if ($state.Count -ge $MaxNodes -or $level -gt $Depth) { return }
        $line = Describe $element
        if ($Filter) {
            $c = $element.Current
            if ("$($c.AutomationId) $($c.Name) $($c.ClassName)" -like "*$Filter*") {
                $state.Lines.Add("$path > $line"); $state.Count++
            }
        }
        else {
            $state.Lines.Add(('  ' * $level) + $line); $state.Count++
        }
        $c = $element.Current
        $step = if ($c.AutomationId) { "#$($c.AutomationId)" } elseif ($c.Name) { "'$($c.Name)'" } else { $c.ClassName }
        $child = $walker.GetFirstChild($element)
        while ($child) {
            Walk $child ($level + 1) "$path/$step"
            $child = $walker.GetNextSibling($child)
        }
    }

    foreach ($r in $roots) { Walk $r 0 '' }
    if ($state.Count -ge $MaxNodes) {
        $state.Lines.Add("... stopped at $MaxNodes elements; use -Root, -Filter or -MaxNodes.")
    }
    return $state.Lines
}

#endregion

#region Screenshots

function Save-ProScreenshot {
    <#
    .SYNOPSIS
    Saves a PNG of ArcGIS Pro's windows, with any dialog or menu over them,
    or of one element, and returns its path.

    .PARAMETER Path
    Where to save it. Defaults to artifacts/pro-session/screenshots/<time>.png.

    .PARAMETER Id
    The automation id of an element to crop to, such as a pane: esri_core_contentsDockPane.

    .PARAMETER Name
    The name of an element to crop to.

    .PARAMETER Scale
    Scales the image, such as 0.5 for half size. Defaults to 1.

    .PARAMETER Background
    Draws Pro's windows without bringing Pro to the front, so it works when
    other windows cover Pro. The map, drawn with DirectX, comes out black:
    use Invoke-SoundChartsProbe export-map for the map alone.
    #>
    [CmdletBinding()]
    param(
        [string] $Path,
        [string] $Id,
        [string] $Name,
        [ValidateRange(0.1, 1.0)]
        [double] $Scale = 1.0,
        [switch] $Background
    )
    if (-not $Path) {
        $folder = Join-Path $script:RepoRoot 'artifacts\pro-session\screenshots'
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        $Path = Join-Path $folder "$(Get-Date -Format 'HHmmss-fff').png"
    }
    $Path = [IO.Path]::GetFullPath($Path)

    $origin = New-Object System.Drawing.Point
    $processId = Get-ProProcessId
    $mainWindow = (Get-Process -Id $processId).MainWindowHandle
    $image = [ProDriver.Native]::Capture($processId, $mainWindow, [bool]$Background, [ref] $origin)
    try {
        if ($Id -or $Name) {
            $bounds = (Resolve-ProElement $Id $Name '').Current.BoundingRectangle
            $crop = New-Object System.Drawing.Rectangle(([int]$bounds.X - $origin.X), ([int]$bounds.Y - $origin.Y), [int]$bounds.Width, [int]$bounds.Height)
            $crop.Intersect((New-Object System.Drawing.Rectangle(0, 0, $image.Width, $image.Height)))
            if ($crop.Width -le 0 -or $crop.Height -le 0) {
                throw "$Id$Name isn't on screen."
            }
            $cropped = $image.Clone($crop, $image.PixelFormat)
            $image.Dispose()
            $image = $cropped
        }
        if ($Scale -lt 1.0) {
            $scaled = New-Object System.Drawing.Bitmap($image, [int]($image.Width * $Scale), [int]($image.Height * $Scale))
            $image.Dispose()
            $image = $scaled
        }
        $image.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $image.Dispose()
    }
    return $Path
}

#endregion

#region SoundCharts probe and log

function Invoke-SoundChartsProbe {
    <#
    .SYNOPSIS
    Runs one of the agent probe's actions inside Pro and returns its result.
    Get-SoundChartsProbeAction lists them.

    .EXAMPLE
    Invoke-SoundChartsProbe add-data @{ paths = @('C:\data\101AA00DS0003.000') }

    .EXAMPLE
    Invoke-SoundChartsProbe set-map-time @{ time = '2025-12-17T13:00:00Z' }
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory, Position = 0)] [string] $Action,
        [Parameter(Position = 1)] [hashtable] $Arguments = @{},
        [int] $TimeoutSeconds = 600
    )
    $session = Get-ProSession
    $body = $Arguments | ConvertTo-Json -Depth 10 -Compress
    try {
        return Invoke-RestMethod -Method Post -Uri "$($session.probeUrl)actions/$Action" -Body ([Text.Encoding]::UTF8.GetBytes($body)) -ContentType 'application/json; charset=utf-8' -TimeoutSec $TimeoutSeconds
    }
    catch {
        $detail = $_.ErrorDetails.Message
        if ($detail) {
            throw "$Action failed: $((ConvertFrom-Json $detail).error)"
        }
        throw
    }
}

function Get-SoundChartsProbeAction {
    <#
    .SYNOPSIS
    Lists the agent probe's actions and their arguments.
    #>
    [CmdletBinding()]
    param()
    $session = Get-ProSession
    return Invoke-RestMethod -Uri "$($session.probeUrl)actions"
}

function Get-SoundChartsState {
    <#
    .SYNOPSIS
    Describes the project, the active map view and each layer, with SoundCharts
    markers, chart servers, WMTS Time and the time layers' status.

    .PARAMETER Json
    Returns the JSON text instead of objects.
    #>
    [CmdletBinding()]
    param([switch] $Json)
    $session = Get-ProSession
    $response = Invoke-WebRequest -UseBasicParsing -Uri "$($session.probeUrl)state" -TimeoutSec 120
    $text = [Text.Encoding]::UTF8.GetString($response.RawContentStream.ToArray())
    if ($Json) {
        return $text
    }
    return $text | ConvertFrom-Json
}

function Get-SoundChartsLog {
    <#
    .SYNOPSIS
    Reads today's SoundCharts log: the add-in's events and each chart server's output.

    .PARAMETER Tail
    How many of the last lines to return. Defaults to 40.

    .PARAMETER Pattern
    Returns only lines matching this regular expression, such as 'ERROR|WARN'.

    .PARAMETER SinceStart
    Returns only lines written since Start-ProSession.
    #>
    [CmdletBinding()]
    param(
        [int] $Tail = 40,
        [string] $Pattern,
        [switch] $SinceStart
    )
    $folder = Join-Path $env:LOCALAPPDATA 'SoundCharts\ArcGIS\logs'
    $file = Get-ChildItem -LiteralPath $folder -Filter 'soundcharts-*.log' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $file) {
        throw "No SoundCharts log in $folder."
    }
    $lines = Get-Content -LiteralPath $file.FullName -Encoding UTF8
    if ($SinceStart -and (Test-Path -LiteralPath $script:SessionFile)) {
        $started = [DateTimeOffset]::Parse((Get-Content -Raw -LiteralPath $script:SessionFile | ConvertFrom-Json).started)
        $lines = $lines | Where-Object {
            $stamp = [DateTimeOffset]::MinValue
            -not ($_ -match '^(\S+)') -or -not [DateTimeOffset]::TryParse($Matches[1], [ref] $stamp) -or $stamp -ge $started
        }
    }
    if ($Pattern) {
        $lines = $lines | Where-Object { $_ -match $Pattern }
    }
    return $lines | Select-Object -Last $Tail
}

#endregion

Export-ModuleMember -Function Start-ProSession, Stop-ProSession, Get-ProSession, Get-ProWindow, Find-ProElement, Wait-ProElement,
    Invoke-ProControl, Set-ProValue, Get-ProUiTree, Save-ProScreenshot, Invoke-SoundChartsProbe, Get-SoundChartsProbeAction,
    Get-SoundChartsState, Get-SoundChartsLog
