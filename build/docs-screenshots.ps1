<#
.SYNOPSIS
Regenerates the screenshots in docs/screenshots from a build of the studio.

.DESCRIPTION
Everything runs in the offline view used by the tests: no printer, no network, no sound device, and an empty melody
library, so no personal file can appear in a picture. Windows are never activated: the studio is shown off screen
without taking the keyboard from the application in front, and dialogs are drawn without being shown. Only the
client area is saved, as the studio draws it. The guided tour is drawn as Windows composes it: the studio, dimmed
at the overlay's 58 % except the highlighted area, with the tour card on top.

.EXAMPLE
dotnet build PrinterMelody.slnx -c Debug
pwsh -NoProfile -File build/docs-screenshots.ps1
#>
param(
    [string]$Configuration = 'Debug',
    [string]$OutDir = (Join-Path $PSScriptRoot '..\docs\screenshots')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -Namespace DocsScreenshots -Name Native -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern bool ShowWindow(System.IntPtr window, int command);
'@

$dll = Join-Path $PSScriptRoot "..\src\PrinterMelody.App\bin\$Configuration\net8.0-windows\SparkXMelodyStudio.dll"
$assembly = [System.Reflection.Assembly]::LoadFrom((Resolve-Path $dll))
$flags = [System.Reflection.BindingFlags]'Instance,Static,Public,NonPublic'
$localizer = $assembly.GetType('PrinterMelody.Core.Localizer')
$formType = $assembly.GetType('PrinterMelody.App.MainForm')
$themeType = $assembly.GetType('PrinterMelody.App.Theme')
$presetsType = $assembly.GetType('PrinterMelody.App.MelodyPresets')
$presets = $presetsType.GetField('All').GetValue($null)
$createControl = [System.Windows.Forms.Control].GetMethod('CreateControl', $flags, $null, [type[]]@([bool]), $null)
$onClick = [System.Windows.Forms.Control].GetMethod('OnClick', $flags)
$onShown = [System.Windows.Forms.Form].GetMethod('OnShown', $flags)
$library = Join-Path ([System.IO.Path]::GetTempPath()) ('printmelody-screenshots-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $OutDir, $library | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$ShowNoActivate = 4

function Use-Language([string]$Language) {
    $localizer.GetMethod('Use').Invoke($null, [object[]]@($Language)) | Out-Null
}

function Get-Text([string]$English) {
    $localizer.GetMethod('T', [type[]]@([string])).Invoke($null, [object[]]@($English))
}

function Get-Preset([string]$Name) {
    foreach ($preset in $presets) {
        # The preset itself, not the PowerShell wrapper around it, goes to the studio's methods.
        if ($preset.Name -eq $Name) { return $preset.psobject.BaseObject }
    }
    throw "No preset named $Name"
}

function Wait-Ui([int]$Milliseconds) {
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt $Milliseconds) {
        [System.Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 2
    }
}

function Show-Quietly([System.Windows.Forms.Form]$Window) {
    $Window.StartPosition = [System.Windows.Forms.FormStartPosition]::Manual
    $Window.Location = [System.Drawing.Point]::new(-6000, -6000)
    $createControl.Invoke($Window, [object[]]@($true)) | Out-Null
    [DocsScreenshots.Native]::ShowWindow($Window.Handle, $ShowNoActivate) | Out-Null
    Wait-Ui 150
}

function Get-ClientBitmap([System.Windows.Forms.Form]$Window) {
    Wait-Ui 150
    $whole = [System.Drawing.Bitmap]::new($Window.Width, $Window.Height)
    $Window.DrawToBitmap($whole, [System.Drawing.Rectangle]::new(0, 0, $Window.Width, $Window.Height))
    $origin = $Window.PointToScreen([System.Drawing.Point]::Empty)
    $area = [System.Drawing.Rectangle]::new($origin.X - $Window.Left, $origin.Y - $Window.Top, $Window.ClientSize.Width, $Window.ClientSize.Height)
    $client = $whole.Clone($area, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $whole.Dispose()
    $client
}

function Save-Picture([System.Drawing.Bitmap]$Picture, [string]$Name) {
    $path = Join-Path $OutDir $Name
    $Picture.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    "$Name  $($Picture.Width)x$($Picture.Height)"
    $Picture.Dispose()
}

function Open-Studio([string]$Language, [string]$PresetName) {
    Use-Language $Language
    $studio = $formType.GetConstructor($flags, $null, [type[]]@([bool]), $null).Invoke([object[]]@($true))
    # An empty library: no personal melody appears in the pictures.
    $formType.GetProperty('UserMelodiesDir', $flags).SetValue($studio, $library)
    # Shown without activation, as the tests do; the guided tour is then quiet as well.
    $formType.GetProperty('ShowQuietly', $flags).SetValue($studio, $true)
    $studio.StartPosition = [System.Windows.Forms.FormStartPosition]::Manual
    $studio.Location = [System.Drawing.Point]::new(-6000, -6000)
    $studio.Show()
    Wait-Ui 200
    $null = $formType.GetMethod('RefreshUserLibrary', $flags).Invoke($studio, $null)
    $preset = (Get-Preset $PresetName).psobject.BaseObject
    $null = $formType.GetMethod('LoadPresetIntoActiveSlot', $flags).Invoke($studio, [object[]]@($preset, $false))
    Wait-Ui 200
    return $studio
}

# --- The studio in English and Italian ---

$studio = Open-Studio 'en' '✓ Minuet in G'
Save-Picture (Get-ClientBitmap $studio) 'studio-en.png'

# --- The sheet music of a preset in 3/4 that starts on an upbeat ---

$birthday = (Get-Preset '✓ Happy Birthday').psobject.BaseObject
$melody = $presetsType.GetMethod('ToMelody').Invoke($null, [object[]]@($birthday))
$sheet = $formType.GetMethod('BuildSheetMusicDialog', $flags).Invoke($studio, [object[]]@($melody, [string]'START M1', [bool]$false))
Show-Quietly $sheet
$onShown.Invoke($sheet, [object[]]@([EventArgs]::Empty)) | Out-Null
Save-Picture (Get-ClientBitmap $sheet) 'sheet-music.png'
$sheet.Close()
$sheet.Dispose()

# --- Live recording in 3/4: silent clicks, keys pressed by the script at the time of each beat ---

$roll = $formType.GetField('_pianoRoll', $flags).GetValue($studio)
$roll.SetTime([System.Activator]::CreateInstance($assembly.GetType('PrinterMelody.Core.TimeSignature'), @([int]3, [int]4)), [double]0)
$formType.GetField('_bpm', $flags).GetValue($studio).Value = 120
$sound = $formType.GetProperty('CreateLiveSound', $flags).GetValue($studio).Invoke()
$live = $formType.GetMethod('BuildLiveDialog', $flags).Invoke($studio, [object[]]@($sound))
$live.StartPosition = [System.Windows.Forms.FormStartPosition]::Manual
$live.Location = [System.Drawing.Point]::new(-6000, -6000)
$createControl.Invoke($live, [object[]]@($true)) | Out-Null
function Click-Button([System.Windows.Forms.Form]$Window, [string]$English) {
    $caption = Get-Text $English
    $button = $Window.Controls | Where-Object { $_.Text -eq $caption } | Select-Object -First 1
    if ($null -eq $button) { throw "No button $caption" }
    $onClick.Invoke($button, [object[]]@([EventArgs]::Empty)) | Out-Null
}
Click-Button $live '● Record'
$session = $formType.GetField('_live', $flags).GetValue($studio)
function Wait-Beat([double]$Beat) {
    $target = ($Beat + $session.CountInBeats) * 0.5
    while ($session.Seconds -lt $target) {
        [System.Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 1
    }
}
# G on the last click of the count-in | C C D | E (a whole bar) | D C B | A
foreach ($key in @(@(-1, 67), @(0, 72), @(1, 72), @(2, 74), @(3, 76), @(6, 74), @(6.5, 72), @(7, 71), @(8, 69))) {
    Wait-Beat $key[0]
    $session.Press([int]$key[1], $false)
}
Wait-Beat 9
$session.Release(69, $false)
Click-Button $live '■ Stop'
Save-Picture (Get-ClientBitmap $live) 'live-recording.png'
Click-Button $live 'Cancel'
$live.Dispose()
$studio.Close()
$studio.Dispose()

# --- The guided tour on the melody library, as the overlay and the card compose it ---

$studio = Open-Studio 'en' '✓ Minuet in G'
$null = $formType.GetMethod('StartTour', $flags).Invoke($studio, $null)
$tour = $formType.GetField('_tour', $flags).GetValue($studio)
$tour.GoTo(2)
Wait-Ui 300
$picture = Get-ClientBitmap $studio
$origin = $studio.PointToScreen([System.Drawing.Point]::Empty)
$spot = $tour.CurrentSpot
$graphics = [System.Drawing.Graphics]::FromImage($picture)
$graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$veil = [System.Drawing.Bitmap]::new($picture.Width, $picture.Height, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$veilGraphics = [System.Drawing.Graphics]::FromImage($veil)
$veilGraphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$veilGraphics.Clear([System.Drawing.Color]::Black)
if ($null -ne $spot) {
    $relative = [System.Drawing.Rectangle]::new($spot.X - $origin.X, $spot.Y - $origin.Y, $spot.Width, $spot.Height)
    $hole = [System.Drawing.Rectangle]::Inflate($relative, 6, 6)
    $roundedRect = $themeType.GetMethod('RoundedRect', $flags)
    $holePath = $roundedRect.Invoke($null, [object[]]@($hole, 8))
    $veilGraphics.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
    $clear = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::Transparent)
    $veilGraphics.FillPath($clear, $holePath)
    $veilGraphics.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceOver
    $accent = $themeType.GetField('AccentHover', $flags)
    $ringColor = if ($null -ne $accent) { $accent.GetValue($null) } else { $themeType.GetProperty('AccentHover', $flags).GetValue($null) }
    $ring = [System.Drawing.Pen]::new($ringColor, 4)
    $ringPath = $roundedRect.Invoke($null, [object[]]@([System.Drawing.Rectangle]::Inflate($hole, 2, 2), 10))
    $veilGraphics.SetClip($holePath, [System.Drawing.Drawing2D.CombineMode]::Exclude)
    $veilGraphics.DrawPath($ring, $ringPath)
}
$veilGraphics.Dispose()
$matrix = [System.Drawing.Imaging.ColorMatrix]::new()
$matrix.Matrix33 = 0.58
$attributes = [System.Drawing.Imaging.ImageAttributes]::new()
$attributes.SetColorMatrix($matrix)
$graphics.DrawImage($veil, [System.Drawing.Rectangle]::new(0, 0, $picture.Width, $picture.Height), 0, 0, $picture.Width, $picture.Height, [System.Drawing.GraphicsUnit]::Pixel, $attributes)
$card = $tour.GetType().GetProperty('Callout', $flags).GetValue($tour)
$cardPicture = [System.Drawing.Bitmap]::new($card.Width, $card.Height)
$card.DrawToBitmap($cardPicture, [System.Drawing.Rectangle]::new(0, 0, $card.Width, $card.Height))
# The card goes where the tour places it beside the highlighted area, worked out for the studio on screen: off
# screen, the tour keeps it inside the visible screen instead.
$work = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
$onScreen = [System.Drawing.Rectangle]::new($work.Left + 20, $work.Top + 20, $picture.Width, $picture.Height)
$placed = if ($null -ne $spot) {
    [System.Nullable[System.Drawing.Rectangle]][System.Drawing.Rectangle]::new($relative.X + $onScreen.X, $relative.Y + $onScreen.Y, $relative.Width, $relative.Height)
} else { $null }
$position = $tour.GetType().GetMethod('Position', $flags).Invoke($null, [object[]]@($card.Size, $onScreen, $placed))
# A card that would reach over the title bar is kept inside the picture, as on a window at the top of the screen.
$cardX = [Math]::Min([Math]::Max(8, $position.X - $onScreen.X), $picture.Width - $card.Width - 8)
$cardY = [Math]::Min([Math]::Max(8, $position.Y - $onScreen.Y), $picture.Height - $card.Height - 8)
$graphics.DrawImage($cardPicture, $cardX, $cardY)
$graphics.Dispose()
$cardPicture.Dispose()
$veil.Dispose()
Save-Picture $picture 'guided-tour.png'
"tour step: $($tour.Index + 1) of $($tour.Steps.Count), spot: $spot"
$tour.Dispose()
$studio.Close()
$studio.Dispose()

# --- The studio in Italian, with a tune in 6/8 that starts on an upbeat ---

$studio = Open-Studio 'it' '✓ Greensleeves'
Save-Picture (Get-ClientBitmap $studio) 'studio-it.png'
$studio.Close()
$studio.Dispose()

Remove-Item -Recurse -Force $library
