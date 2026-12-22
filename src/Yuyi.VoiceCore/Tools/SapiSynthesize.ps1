param(
    [Parameter(Mandatory = $true)][string]$TextFile,
    [Parameter(Mandatory = $true)][string]$OutputFile,
    [string]$Voice = "",
    [switch]$OneCore
)

$ErrorActionPreference = "Stop"
$text = [IO.File]::ReadAllText($TextFile, [Text.Encoding]::UTF8)
if ([string]::IsNullOrWhiteSpace($text)) { throw "No text to synthesize." }

if ($OneCore) {
    try {
        if ([string]::IsNullOrWhiteSpace($Voice)) { throw "No OneCore voice was selected." }
        Add-Type -AssemblyName System.Runtime.WindowsRuntime
        $null = [Windows.Media.SpeechSynthesis.SpeechSynthesizer, Windows.Media.SpeechSynthesis, ContentType=WindowsRuntime]
        $null = [Windows.Storage.Streams.DataReader, Windows.Storage.Streams, ContentType=WindowsRuntime]
        $asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
            $_.Name -eq "AsTask" -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq "IAsyncOperation``1"
        })[0]
        function AwaitOneCore($WinRtTask, [type]$ResultType) {
            $asTask = $asTaskGeneric.MakeGenericMethod($ResultType)
            $netTask = $asTask.Invoke($null, @($WinRtTask))
            $netTask.Wait(-1) | Out-Null
            $netTask.Result
        }

        $synth = New-Object Windows.Media.SpeechSynthesis.SpeechSynthesizer
        $voiceObj = [Windows.Media.SpeechSynthesis.SpeechSynthesizer]::AllVoices |
            Where-Object { $_.DisplayName -eq $Voice } | Select-Object -First 1
        if ($null -eq $voiceObj) { throw "The selected OneCore voice is not installed." }
        $synth.Voice = $voiceObj
        $stream = AwaitOneCore ($synth.SynthesizeTextToStreamAsync($text)) ([Windows.Media.SpeechSynthesis.SpeechSynthesisStream])
        $size = [uint32]$stream.Size
        if ($size -eq 0) { throw "OneCore speech synthesis returned no audio." }
        $reader = New-Object Windows.Storage.Streams.DataReader($stream.GetInputStreamAt(0))
        $null = AwaitOneCore ($reader.LoadAsync($size)) ([uint32])
        $bytes = New-Object byte[] $size
        $reader.ReadBytes($bytes)
        [IO.File]::WriteAllBytes($OutputFile, $bytes)
        $reader.Dispose()
        $synth.Dispose()
        exit 0
    } catch {
        [Console]::Error.WriteLine($_.Exception.Message)
        exit 1
    }
}

Add-Type -AssemblyName System.Speech
$synth = New-Object System.Speech.Synthesis.SpeechSynthesizer
try {
    if (-not [string]::IsNullOrWhiteSpace($Voice)) {
        $synth.SelectVoice($Voice)
    } else {
        $english = $synth.GetInstalledVoices() |
            Where-Object { $_.Enabled -and $_.VoiceInfo.Culture.Name -like "en*" } |
            Select-Object -First 1
        if ($english) { $synth.SelectVoice($english.VoiceInfo.Name) }
    }
    $synth.Rate = 0
    $synth.Volume = 100
    $synth.SetOutputToWaveFile($OutputFile)
    $synth.Speak($text)
    $synth.SetOutputToNull()
}
finally {
    $synth.Dispose()
}

if (-not (Test-Path -LiteralPath $OutputFile)) { exit 2 }
if ((Get-Item -LiteralPath $OutputFile).Length -lt 100) { exit 3 }
exit 0
