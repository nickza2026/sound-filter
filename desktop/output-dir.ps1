$source = Get-Content "$PSScriptRoot\App.cs" -Raw -Encoding UTF8
if ($source -notmatch 'public const string Number="(\d+\.\d+\.\d+)";') { throw 'BuildInfo.Number missing' }
"bin\v$($Matches[1])"
