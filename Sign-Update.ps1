param([Parameter(Mandatory=$true)][string]$Executable, [Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
$exe=(Get-Item -LiteralPath $Executable).FullName
if((Split-Path -Leaf $exe) -cne 'Hub.exe'){throw 'Only Hub.exe is supported'}
$ve=[Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
if($ve.ProductName -cne 'Hub'){throw 'Executable product is not Hub'}
$out=[IO.Path]::GetFullPath($OutputDirectory)
[void][IO.Directory]::CreateDirectory($out)
$version=[Version]::new($ve.FileMajorPart,$ve.FileMinorPart,$ve.FileBuildPart,$ve.FilePrivatePart)
$hash=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest=[Text.Encoding]::ASCII.GetBytes("hub-update-v1"+[char]10+$version.ToString()+[char]10+$hash+[char]10)
$key=[Security.Cryptography.CngKey]::Open('uvi0n.Hub.ReleaseSigning.v1',[Security.Cryptography.CngProvider]::MicrosoftSoftwareKeyStorageProvider)
try{
 $rsa=[Security.Cryptography.RSACng]::new($key)
 if($key.KeySize -ne 3072 -or $key.ExportPolicy -ne [Security.Cryptography.CngExportPolicies]::None -or [Convert]::ToBase64String($rsa.ExportParameters($false).Modulus) -cne 'oc8kMXTwMkr4NKIFxRsfuKVjwt6qhB279jgI5IBosCs0DBuSK5njhbnz2LyI8r5nkEIvOYOUgHlx64bhQSC9aZCE5Vg6FdJ11zScDisXdIDqFGEFI88SqmtS3R1nBvQBdHU7et+W6gxAUXdp3WPRoT6AW+KgKK777TEGD2stFLbPwGyGeRVQU+byJQ/YRrWXSc2EK0V+i7TzICuOG6cOn7fuwcC+gDknmg0WeqElr7Ge4PYKDTpnnYQFSV5EA4SyelhQcnMH4PrUN8V2aYxDfgmYeZFitYmFQy4rCgwk3PeAIHmlWkhTXnLCzhNgGf11sR7aeU8M5DtsS9liMPUQORrN48B0dhxvmZKaBYDhljQf/lTSboaqvvij4/3TiZ0tI9cbnrDWwcPK9yuryZ9M2JEX2c7NI2di4mVHplJjpNt0EvTf4KiS9MJXIA5nh14wWxLvvBdkDQ5mitUJkGBucb/GkMmOO6dJZq7bcQKxxK5KoAw6nm9E8QAcgDEJeCtZ'){throw 'Wrong release signing key'}
 $signature=$rsa.SignData($manifest,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
 if($signature.Length -ne 384){throw 'Wrong signing key length'}
 [IO.File]::WriteAllBytes((Join-Path $out 'hub-update.txt'),$manifest)
 [IO.File]::WriteAllBytes((Join-Path $out 'hub-update.sig'),$signature)
 [IO.File]::Copy($exe,(Join-Path $out 'Hub-update.exe'),$true)
}finally{if($rsa){$rsa.Dispose()};$key.Dispose()}