# The whole way of a new user on a disposable computer: install, press the buttons in the window, get the real models,
# recognize speech. Then the way of a person who already has the models: old version, update, nothing is downloaded again.
# Runs before every release and must not be skipped (#184). Uses the real profile, so it refuses to run on a lived-in one.
param([Parameter(Mandatory)][string]$SetupPath, [Parameter(Mandatory)][string]$PreviousSetup)
$ErrorActionPreference = 'Stop'
$env:HANDY_STENO_LANG = 'ru' # The windows are looked up by their Russian names.
$setup = (Get-Item $SetupPath).FullName
$previous = (Get-Item $PreviousSetup).FullName
if ((Split-Path $setup -Leaf) -eq (Split-Path $previous -Leaf)) { throw 'Two different builds are required' }
$data = Join-Path $env:LOCALAPPDATA 'HandySteno'
$app = Join-Path $env:LOCALAPPDATA 'Programs\HandySteno'
if ((Test-Path $data) -or (Test-Path $app)) { throw 'The program or its data are on this computer. The test needs a clean one.' }
$exe = "$app\app\HandySteno.exe"
$models = "$data\models"
$work = (New-Item -ItemType Directory (Join-Path ([IO.Path]::GetTempPath()) ('steno-user-' + [guid]::NewGuid().ToString('N')))).FullName
$clock = [Diagnostics.Stopwatch]::StartNew()
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Speech

function Say($text) { Write-Host ('{0,5:0} s  {1}' -f $clock.Elapsed.TotalSeconds, $text) }
function Check($condition, $what) { if (-not $condition) { throw "FAILED: $what" }; Say "ok  $what" }
function Install($file) {
    $run = Start-Process $file -PassThru -Wait -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/LOG=`"$work\setup.log`""
    return $run.ExitCode
}
function Wait-For([scriptblock]$ready, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        if ($found = & $ready) { return $found }
        Start-Sleep -Milliseconds 500
    }
    return $null
}

# What a person sees in the windows of the program: names of the visible elements.
function Find-Elements($process) {
    $mine = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    foreach ($window in [System.Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $mine)) {
        $window
        try { $window.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) } catch { } # It has just closed.
    }
}
function Read-Names($process) {
    @(Find-Elements $process | ForEach-Object { try { if (-not $_.Current.IsOffscreen) { $_.Current.Name } } catch { } } | Where-Object { $_ })
}
function Find-Button($process, $name) {
    Find-Elements $process | Where-Object {
        try { $_.Current.Name -eq $name -and $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button -and
            -not $_.Current.IsOffscreen -and $_.Current.IsEnabled } catch { $false }
    } | Select-Object -First 1
}
function Press($process, $name) {
    $button = Wait-For { Find-Button $process $name } 60
    if (-not $button) { Say "In the window: $((Read-Names $process) -join ' | ')" }
    Check $button "the button «$name» is in the window"
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
# The list of a folder shows the old size of a file that is still being written, often 0. An open file knows the real one.
function Get-Size($file) {
    try { $open = [IO.File]::Open($file.FullName, 'Open', 'Read', 'ReadWrite, Delete') } catch { return $file.Length }
    try { $open.Length } finally { $open.Dispose() }
}
function Get-Loaded { [long](Get-ChildItem $models -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object { Get-Size $_ } | Measure-Object -Sum).Sum }
function Exit-Program($process) {
    $exit = [Threading.EventWaitHandle]::OpenExisting('Local\HandySteno-exit'); [void]$exit.Set(); $exit.Dispose()
    Check ($process.WaitForExit(60000)) 'the program exits'
}

# Invented speech, said by Windows itself.
function New-Speech {
    $format = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, 'Sixteen', 'Mono')
    $voice = New-Object System.Speech.Synthesis.SpeechSynthesizer
    $voice.SelectVoiceByHints('NotSet', 'NotSet', 0, [Globalization.CultureInfo]'en-US')
    $voice.SetOutputToWaveFile("$work\speech.wav", $format)
    $voice.Speak('Good morning everyone. The meeting about the new garden starts on Tuesday. Please bring the green umbrella and the blue notebook.')
    $voice.SetOutputToWaveFile("$work\silence.wav", $format)
    $pause = New-Object System.Speech.Synthesis.PromptBuilder
    $pause.AppendBreak([TimeSpan]::FromSeconds(3))
    $voice.Speak($pause)
    $voice.Dispose()
}
function Test-Recognition {
    $env:PYTHONUTF8 = 1
    $before = @(Get-ChildItem "$data\recordings" -Recurse -Filter session.txt -ErrorAction SilentlyContinue | ForEach-Object FullName)
    & "$app\runtime\python\python.exe" -B "$app\core\main.py" --no-diarization --simulate "$work\silence.wav" "$work\speech.wav" | Out-Host
    Check ($LASTEXITCODE -eq 0) 'the installed core works through a conversation'
    $made = Get-ChildItem "$data\recordings" -Recurse -Filter session.txt | Where-Object FullName -notin $before | Select-Object -First 1
    Check $made 'the transcript is saved'
    $text = Get-Content $made.FullName -Raw -Encoding UTF8
    $heard = @('meeting', 'garden', 'Tuesday', 'umbrella', 'notebook' | Where-Object { $text -match $_ })
    Say "Heard: $text"
    Check ($heard.Count -ge 4) "the speech is recognized ($($heard.Count) words of 5)"
}

$window = $null
try {
    New-Speech
    Say '--- A new user'
    Check ((Install $setup) -eq 0) 'the program installs'
    $window = Start-Process $exe -PassThru
    Press $window 'Скачать'
    Check (Wait-For { (Get-Loaded) -gt 300MB } 600) 'the models are being downloaded'
    Press $window 'Приостановить'
    Check (Wait-For { Find-Button $window 'Продолжить' } 60) 'the download is paused'
    Check (-not (Test-Path "$models\ready")) 'and the models are not called ready'
    $kept = Get-Loaded
    Press $window 'Продолжить'
    $deadline = (Get-Date).AddMinutes(30)
    $told = ''
    # The second speech model is prepared last.
    while (-not (Test-Path "$models\gigaam-text\ready")) {
        if ($window.HasExited) { throw 'FAILED: the program has closed' }
        if ((Get-Date) -gt $deadline) { throw "FAILED: the models are not ready in time: $((Read-Names $window) -join ' | ')" }
        # «Continue» instead of «Pause» means that the preparation stopped with an error.
        if ((Find-Button $window 'Продолжить') -and (Wait-For { -not (Find-Button $window 'Продолжить') } 10) -eq $null -and
            -not (Test-Path "$models\gigaam-text\ready")) { throw "FAILED: the preparation stopped: $((Read-Names $window) -join ' | ')" }
        # A file gets its final name between two looks, so one short look is not enough.
        Check (Wait-For { (Get-Loaded) -ge $kept -or (Test-Path "$models\parakeet\encoder-int8.xml") } 10) 'what was downloaded is kept' 6>$null
        $step = @(Read-Names $window | Where-Object { $_ -match '^(Скачиваем|Сжимаем|Проверяем)' })[0]
        if ($step -and $step -ne $told) { Say "    $step"; $told = $step }
        Start-Sleep -Seconds 3
    }
    Check (Test-Path "$models\ready") 'both speech models are ready'
    Check (Wait-For { -not (Find-Button $window 'Приостановить') -and -not (Find-Button $window 'Продолжить') -and
        @(Read-Names $window | Where-Object { $_ -like 'Записи*' }).Count } 90) 'the download gives way to «Записи»'
    Exit-Program $window
    Test-Recognition

    Say '--- The models are already here'
    $mark = (Get-Item "$models\ready").LastWriteTimeUtc
    $size = Get-Loaded
    [void](Start-Process "$app\unins000.exe" -PassThru -Wait -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
    Check (Wait-For { -not (Test-Path "$app\app") } 60) 'the program is removed'
    Check ((Test-Path "$models\ready") -and (Test-Path "$models\gigaam-text\ready")) 'the models stay'
    Check ((Install $previous) -eq 0) 'the previous version installs'
    Check ((Install $setup) -eq 0) 'and is updated'
    $window = Start-Process $exe -PassThru
    Check (Wait-For { @(Read-Names $window | Where-Object { $_ -like 'Записи*' }).Count } 90) '«Записи» open'
    Start-Sleep -Seconds 10 # The program asks the core about the models after the start.
    $names = Read-Names $window
    Check (-not ($names | Where-Object { $_ -in 'Скачать', 'Продолжить', 'Осталось скачать модели' })) 'nobody is asked to download again'
    Exit-Program $window
    Check ((Get-Item "$models\ready").LastWriteTimeUtc -eq $mark -and -not (Get-ChildItem $models -Recurse -Filter *.part)) 'nothing was downloaded'
    Test-Recognition
    Say 'Done'
}
catch {
    if (Test-Path "$work\setup.log") { Get-Content "$work\setup.log" -Tail 25 | Out-Host }
    if ($window -and -not $window.HasExited) { Say "In the window: $((Read-Names $window) -join ' | ')" }
    if (Test-Path "$data\support\events.jsonl") { Get-Content "$data\support\events.jsonl" -Tail 10 | Out-Host }
    throw
}
finally { if ($window -and -not $window.HasExited) { $window.Kill() } }
