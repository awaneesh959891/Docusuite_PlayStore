param(
	[string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\android-play'),
	[string]$KeystorePath,
	[string]$KeyAlias = 'docsuiteupload',
	[string]$StorePassword = '8@12A3kx2j4hf',
	[string]$KeyPassword = '8@12A3kx2j4hf',
	[string]$DistinguishedName = 'CN=DocSuite Upload, OU=Mobile, O=DocSuite, L=City, S=State, C=IN',
	[string]$ApplicationId = 'com.awaneesh.docsuite',
	[int]$VersionCode = 0,
	[string]$VersionName = ''
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '..\MauiApp.csproj'
$output = [IO.Path]::GetFullPath($OutputDirectory)

New-Item -ItemType Directory -Path $output -Force | Out-Null

if ([string]::IsNullOrWhiteSpace($KeystorePath)) {
	$keysDirectory = 'C:\DocSuiteKeys'
	if (Test-Path $keysDirectory) {
		$foundKey = Get-ChildItem -Path $keysDirectory -Recurse -File -ErrorAction SilentlyContinue |
			Where-Object { $_.Extension -in '.jks', '.keystore', '.p12' } |
			Select-Object -First 1
		if ($foundKey) {
			$KeystorePath = $foundKey.FullName
			Write-Host "Using keystore from $($keysDirectory): $KeystorePath" -ForegroundColor Cyan
		}
	}

	if ([string]::IsNullOrWhiteSpace($KeystorePath)) {
		$KeystorePath = Join-Path $output 'docsuite-upload.keystore'
	}
}
$KeystorePath = [IO.Path]::GetFullPath($KeystorePath)
$keystoreDirectory = Split-Path $KeystorePath -Parent
New-Item -ItemType Directory -Path $keystoreDirectory -Force | Out-Null

$credentialsFile = Join-Path $output 'google-play-keystore-info.txt'

if (Test-Path $KeystorePath) {
	$candidateCreds = @(
		(Join-Path $keystoreDirectory 'google-play-keystore-info.txt'),
		(Join-Path $keystoreDirectory 'key-info.txt'),
		(Join-Path $keystoreDirectory 'credentials.txt'),
		$credentialsFile
	) | Where-Object { Test-Path $_ }

	if (([string]::IsNullOrWhiteSpace($StorePassword) -or [string]::IsNullOrWhiteSpace($KeyPassword) -or [string]::IsNullOrWhiteSpace($KeyAlias)) -and $candidateCreds.Count -gt 0) {
		$saved = @{}
		foreach ($line in Get-Content $candidateCreds[0]) {
			if ($line -match '^(?<k>[^=]+)=(?<v>.*)$') {
				$saved[$matches['k']] = $matches['v']
			}
		}

		if ([string]::IsNullOrWhiteSpace($StorePassword) -and $saved.ContainsKey('StorePassword')) {
			$StorePassword = $saved['StorePassword']
		}
		if ([string]::IsNullOrWhiteSpace($KeyPassword) -and $saved.ContainsKey('KeyPassword')) {
			$KeyPassword = $saved['KeyPassword']
		}
		if ($saved.ContainsKey('KeyAlias') -and -not [string]::IsNullOrWhiteSpace($saved['KeyAlias'])) {
			$KeyAlias = $saved['KeyAlias'].Trim()
		}
	}

	if ([string]::IsNullOrWhiteSpace($KeyPassword) -and -not [string]::IsNullOrWhiteSpace($StorePassword)) {
		$KeyPassword = $StorePassword
	}

	if ([string]::IsNullOrWhiteSpace($StorePassword) -or [string]::IsNullOrWhiteSpace($KeyPassword)) {
		$StorePassword = '8@12A3kx2j4hf'
		$KeyPassword = $StorePassword
	}
}
else {
	if ([string]::IsNullOrWhiteSpace($StorePassword)) {
		$StorePassword = '8@12A3kx2j4hf'
	}
	if ([string]::IsNullOrWhiteSpace($KeyPassword)) {
		$KeyPassword = $StorePassword
	}
}

$keytoolCmd = Get-Command keytool -ErrorAction SilentlyContinue
$keytoolPath = if ($keytoolCmd) { $keytoolCmd.Source } else { $null }

if (-not $keytoolPath -and $env:JAVA_HOME) {
	$candidate = Join-Path $env:JAVA_HOME 'bin\keytool.exe'
	if (Test-Path $candidate) { $keytoolPath = $candidate }
}

if (-not $keytoolPath) {
	$searchPaths = @(
		"$env:ProgramFiles\Microsoft\jdk*",
		"$env:ProgramFiles\Android\jdk*",
		"$env:ProgramFiles\Android\Android Studio\jbr",
		"$env:ProgramFiles\Java\jdk*",
		"$env:ProgramFiles\Eclipse Adoptium\jdk*"
	)
	$jdkCandidates = Get-ChildItem -Path $searchPaths -Directory -ErrorAction SilentlyContinue
	if ($jdkCandidates) {
		foreach ($dir in $jdkCandidates) {
			if ($dir -and $dir.FullName) {
				$candidate = Join-Path $dir.FullName 'bin\keytool.exe'
				if (Test-Path $candidate) {
					$keytoolPath = $candidate
					break
				}
			}
		}
	}
}

if (-not (Test-Path $KeystorePath)) {
	if (-not $keytoolPath) {
		throw 'keytool was not found. Install the OpenJDK / Android JDK workload or set JAVA_HOME.'
	}

	Write-Host 'Creating Android upload keystore...' -ForegroundColor Cyan
	& $keytoolPath -genkeypair -v `
		-keystore $KeystorePath `
		-storepass $StorePassword `
		-keypass $KeyPassword `
		-alias $KeyAlias `
		-keyalg RSA `
		-keysize 4096 `
		-validity 10000 `
		-storetype PKCS12 `
		-dname $DistinguishedName

	if ($LASTEXITCODE -ne 0) {
		throw 'Keystore creation failed.'
	}
}

if ($keytoolPath -and (Test-Path $KeystorePath)) {
	$checkAlias = & $keytoolPath -list -keystore $KeystorePath -storepass $StorePassword 2>&1
	if ($LASTEXITCODE -ne 0) {
		Write-Host "Warning: Could not open keystore with provided password. Output: $checkAlias" -ForegroundColor Yellow
	}
	else {
		$hasAlias = ($checkAlias | Select-String -Pattern "^\s*$([regex]::Escape($KeyAlias))," -SimpleMatch).Length -gt 0
		if (-not $hasAlias) {
			$aliasLine = $checkAlias | Select-String '^\s*([^,]+),\s*.*(?:PrivateKeyEntry|keyEntry)' | Select-Object -First 1
			if ($aliasLine -and $aliasLine.Matches.Groups[1].Value) {
				$KeyAlias = $aliasLine.Matches.Groups[1].Value.Trim()
				Write-Host "Detected keystore alias: $KeyAlias" -ForegroundColor Cyan
			}
		}
	}

	$certInfo = & $keytoolPath -list -v -keystore $KeystorePath -alias $KeyAlias -storepass $StorePassword 2>&1
	$sha1Line = ($certInfo | Select-String 'SHA1:\s*([0-9A-Fa-f:]+)').Line
	if ($sha1Line) {
		Write-Host "Active Keystore $sha1Line" -ForegroundColor Yellow
		$expectedSha1 = '03:B2:E6:D9:54:26:D4:91:A2:14:37:C7:81:FA:50:18:01:C2:4C:39'
		if ($sha1Line -notmatch [regex]::Escape($expectedSha1)) {
			Write-Host "[WARNING] Keystore SHA-1 does NOT match Google Play's expected fingerprint ($expectedSha1)." -ForegroundColor Red
			Write-Host "Exporting public certificate for Google Play upload key reset..." -ForegroundColor Cyan
			$pemPath = Join-Path $output 'upload_certificate.pem'
			& $keytoolPath -export -rfc -keystore $KeystorePath -alias $KeyAlias -storepass $StorePassword -file $pemPath
			Write-Host "Certificate exported to: $pemPath" -ForegroundColor Green
			if (Test-Path 'C:\DocSuiteKeys') {
				Copy-Item $pemPath 'C:\DocSuiteKeys\upload_certificate.pem' -Force
				Write-Host "Mirrored certificate to C:\DocSuiteKeys\upload_certificate.pem" -ForegroundColor Green
			}
		}
	}
}

$publishDirectory = Join-Path $output 'bundle'
if (Test-Path $publishDirectory) {
	Remove-Item -Recurse -Force $publishDirectory
}
New-Item -ItemType Directory -Path $publishDirectory -Force | Out-Null

# Release file locks from background compiler processes
Get-Process -Name VBCSCompiler -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Remove-Item -Path (Join-Path $PSScriptRoot '..\obj\Release\net11.0-android\DocSuite.pdb') -Force -ErrorAction SilentlyContinue

Write-Host 'Building Google Play release AAB...' -ForegroundColor Cyan

$buildArgs = @(
	"publish", $project,
	"-f", "net11.0-android",
	"-c", "Release",
	"-p:ApplicationId=$ApplicationId",
	"-p:AndroidPackageFormat=aab",
	"-p:AndroidKeyStore=true",
	"-p:AndroidSigningKeyStore=$KeystorePath",
	"-p:AndroidSigningStorePass=$StorePassword",
	"-p:AndroidSigningKeyAlias=$KeyAlias",
	"-p:AndroidSigningKeyPass=$KeyPassword",
	"-o", $publishDirectory
)

if ($VersionCode -gt 0) {
	$buildArgs += "-p:ApplicationVersion=$VersionCode"
}
if (-not [string]::IsNullOrWhiteSpace($VersionName)) {
	$buildArgs += "-p:ApplicationDisplayVersion=$VersionName"
}

& dotnet @buildArgs

if ($LASTEXITCODE -ne 0) {
	throw 'Android release build failed.'
}

$aab = Get-ChildItem -Path $publishDirectory -Filter *.aab -Recurse | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $aab) {
	throw "Build completed but no .aab file was found under $publishDirectory."
}

@(
	'IMPORTANT: Keep this file private and backed up. Without this keystore, future app updates will fail.'
	''
	"KeystorePath=$KeystorePath"
	"KeyAlias=$KeyAlias"
	"StorePassword=$StorePassword"
	"KeyPassword=$KeyPassword"
	"DistinguishedName=$DistinguishedName"
) | Set-Content -Path $credentialsFile -Encoding UTF8

if (Test-Path 'C:\DocSuiteKeys') {
	Copy-Item $credentialsFile (Join-Path 'C:\DocSuiteKeys' 'google-play-keystore-info.txt') -Force
}

Write-Host ''
Write-Host 'Google Play release bundle created successfully:' -ForegroundColor Green
Write-Host $aab.FullName
Write-Host "Keystore and credentials: $credentialsFile"
Write-Host 'Upload the .aab file to Google Play Console (Internal testing first).'
