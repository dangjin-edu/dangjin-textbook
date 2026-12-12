param(
    [string]$OutputName = "우리 고장 당진 e교과서.exe",
    [string]$OfflineSnapshotPath = "",
    [switch]$StubOnly
)

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Drawing

$repoRoot = Split-Path -Parent $PSScriptRoot
$cacheDir = Join-Path $PSScriptRoot ".build-cache"
$stageDir = Join-Path $cacheDir "stage"
$distDir = Join-Path $repoRoot "dist"
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$utf8Bom = New-Object System.Text.UTF8Encoding($true)

New-Item -ItemType Directory -Path $cacheDir -Force | Out-Null
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

function ConvertFrom-FirestoreValue {
    param($Val)
    if ($null -eq $Val) { return $null }
    $props = @($Val.PSObject.Properties.Name)
    if ($props -contains "stringValue") { return [string]$Val.stringValue }
    if ($props -contains "integerValue") { return [int64]$Val.integerValue }
    if ($props -contains "doubleValue") { return [double]$Val.doubleValue }
    if ($props -contains "booleanValue") { return [bool]$Val.booleanValue }
    if ($props -contains "nullValue") { return $null }
    if ($props -contains "timestampValue") { return [string]$Val.timestampValue }
    if ($props -contains "arrayValue") {
        $list = New-Object System.Collections.ArrayList
        if ($Val.arrayValue -and $Val.arrayValue.values) {
            foreach ($item in $Val.arrayValue.values) {
                [void]$list.Add((ConvertFrom-FirestoreValue $item))
            }
        }
        return ,($list.ToArray())
    }
    if ($props -contains "mapValue") {
        $map = [ordered]@{}
        if ($Val.mapValue -and $Val.mapValue.fields) {
            foreach ($p in $Val.mapValue.fields.PSObject.Properties) {
                $map[$p.Name] = ConvertFrom-FirestoreValue $p.Value
            }
        }
        return $map
    }
    return $null
}

function Ensure-Download {
    param(
        [string]$Url,
        [string]$TargetPath
    )
    if ((Test-Path -LiteralPath $TargetPath) -and ((Get-Item -LiteralPath $TargetPath).Length -gt 0)) {
        return
    }
    $parent = Split-Path -Parent $TargetPath
    if (-not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    Write-Host "Downloading $Url ..."
    Invoke-WebRequest -Uri $Url -OutFile $TargetPath -UseBasicParsing
}

function Write-TextbookIcon {
    param([string]$IcoPath)
    $sizes = @(48, 32)
    $entries = New-Object System.Collections.ArrayList

    foreach ($sz in $sizes) {
        $bmp = New-Object System.Drawing.Bitmap($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.Clear([System.Drawing.Color]::Transparent)

        $pad = [int][Math]::Round($sz * 0.06)
        $w = $sz - ($pad * 2)
        $r = [int][Math]::Max(4, [Math]::Round($sz * 0.22))

        $bgPath = New-Object System.Drawing.Drawing2D.GraphicsPath
        $bgPath.AddArc($pad, $pad, $r, $r, 180, 90)
        $bgPath.AddArc($pad + $w - $r, $pad, $r, $r, 270, 90)
        $bgPath.AddArc($pad + $w - $r, $pad + $w - $r, $r, $r, 0, 90)
        $bgPath.AddArc($pad, $pad + $w - $r, $r, $r, 90, 90)
        $bgPath.CloseFigure()

        $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            (New-Object System.Drawing.Point($pad, $pad)),
            (New-Object System.Drawing.Point(($pad + $w), ($pad + $w))),
            ([System.Drawing.Color]::FromArgb(255, 29, 78, 216)),
            ([System.Drawing.Color]::FromArgb(255, 16, 185, 129))
        )
        $g.FillPath($brush, $bgPath)

        # Open book pages in white
        $bx = [float]($sz * 0.20)
        $by = [float]($sz * 0.28)
        $bw = [float]($sz * 0.60)
        $bh = [float]($sz * 0.46)
        $midX = [float]($sz * 0.50)

        $leftPage = [System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF($bx, $by)),
            (New-Object System.Drawing.PointF(($midX - ($sz * 0.02)), ($by + ($sz * 0.04)))),
            (New-Object System.Drawing.PointF(($midX - ($sz * 0.02)), ($by + $bh))),
            (New-Object System.Drawing.PointF($bx, ($by + $bh - ($sz * 0.04))))
        )
        $rightPage = [System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF(($midX + ($sz * 0.02)), ($by + ($sz * 0.04)))),
            (New-Object System.Drawing.PointF(($bx + $bw), $by)),
            (New-Object System.Drawing.PointF(($bx + $bw), ($by + $bh - ($sz * 0.04)))),
            (New-Object System.Drawing.PointF(($midX + ($sz * 0.02)), ($by + $bh)))
        )
        $whiteBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(245, 255, 255, 255))
        $g.FillPolygon($whiteBrush, $leftPage)
        $g.FillPolygon($whiteBrush, $rightPage)

        $whiteBrush.Dispose()
        $brush.Dispose()
        $bgPath.Dispose()
        $g.Dispose()

        # Build 32bpp DIB (BITMAPINFOHEADER + bottom-up BGRA pixels + AND mask)
        $stride = $sz * 4
        $xorBytes = New-Object byte[] ($stride * $sz)
        for ($y = 0; $y -lt $sz; $y++) {
            $dstY = ($sz - 1) - $y
            for ($x = 0; $x -lt $sz; $x++) {
                $px = $bmp.GetPixel($x, $y)
                $idx = ($dstY * $stride) + ($x * 4)
                $xorBytes[$idx] = $px.B
                $xorBytes[$idx + 1] = $px.G
                $xorBytes[$idx + 2] = $px.R
                $xorBytes[$idx + 3] = $px.A
            }
        }
        $bmp.Dispose()

        $andRowBytes = [int]([Math]::Ceiling($sz / 32.0) * 4)
        $andBytes = New-Object byte[] ($andRowBytes * $sz)

        $dibMs = New-Object System.IO.MemoryStream
        $bwDib = New-Object System.IO.BinaryWriter($dibMs)
        $bwDib.Write([uint32]40)                 # biSize
        $bwDib.Write([int32]$sz)                 # biWidth
        $bwDib.Write([int32]($sz * 2))          # biHeight (XOR + AND)
        $bwDib.Write([uint16]1)                  # biPlanes
        $bwDib.Write([uint16]32)                 # biBitCount
        $bwDib.Write([uint32]0)                  # biCompression (BI_RGB)
        $bwDib.Write([uint32]$xorBytes.Length)   # biSizeImage
        $bwDib.Write([int32]0)
        $bwDib.Write([int32]0)
        $bwDib.Write([uint32]0)
        $bwDib.Write([uint32]0)
        $bwDib.Write($xorBytes)
        $bwDib.Write($andBytes)
        $bwDib.Flush()
        [void]$entries.Add(@{ Size = $sz; Data = $dibMs.ToArray() })
        $bwDib.Dispose()
        $dibMs.Dispose()
    }

    $icoMs = New-Object System.IO.MemoryStream
    $bwIco = New-Object System.IO.BinaryWriter($icoMs)
    $bwIco.Write([uint16]0)
    $bwIco.Write([uint16]1)
    $bwIco.Write([uint16]$entries.Count)

    $offset = 6 + (16 * $entries.Count)
    foreach ($e in $entries) {
        $dim = [byte]$e.Size
        $bwIco.Write($dim)
        $bwIco.Write($dim)
        $bwIco.Write([byte]0)
        $bwIco.Write([byte]0)
        $bwIco.Write([uint16]1)
        $bwIco.Write([uint16]32)
        $bwIco.Write([uint32]$e.Data.Length)
        $bwIco.Write([uint32]$offset)
        $offset += $e.Data.Length
    }
    foreach ($e in $entries) {
        $bwIco.Write($e.Data)
    }
    $bwIco.Flush()
    [System.IO.File]::WriteAllBytes($IcoPath, $icoMs.ToArray())
    $bwIco.Dispose()
    $icoMs.Dispose()
}

# 1. Download & cache PDF.js and WebView2 NuGet
$pdfMinJs = Join-Path $cacheDir "pdf.min.js"
$pdfWorkerJs = Join-Path $cacheDir "pdf.worker.min.js"
Ensure-Download "https://cdnjs.cloudflare.com/ajax/libs/pdf.js/3.11.174/pdf.min.js" $pdfMinJs
Ensure-Download "https://cdnjs.cloudflare.com/ajax/libs/pdf.js/3.11.174/pdf.worker.min.js" $pdfWorkerJs

$vendorPdfJsDir = Join-Path $PSScriptRoot "vendor\pdfjs"
New-Item -ItemType Directory -Path $vendorPdfJsDir -Force | Out-Null
Copy-Item -LiteralPath $pdfMinJs -Destination (Join-Path $vendorPdfJsDir "pdf.min.js") -Force
Copy-Item -LiteralPath $pdfWorkerJs -Destination (Join-Path $vendorPdfJsDir "pdf.worker.min.js") -Force

$wv2Ver = "1.0.4370.26"
$wv2Nupkg = Join-Path $cacheDir ("microsoft.web.webview2." + $wv2Ver + ".nupkg")
Ensure-Download ("https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/" + $wv2Ver + "/microsoft.web.webview2." + $wv2Ver + ".nupkg") $wv2Nupkg

$wv2ExtractDir = Join-Path $cacheDir ("wv2-" + $wv2Ver)
$wv2CoreDll = Join-Path $wv2ExtractDir "Microsoft.Web.WebView2.Core.dll"
$wv2WinFormsDll = Join-Path $wv2ExtractDir "Microsoft.Web.WebView2.WinForms.dll"
$wv2LoaderX64 = Join-Path $wv2ExtractDir "WebView2Loader.x64.dll"
$wv2LoaderX86 = Join-Path $wv2ExtractDir "WebView2Loader.x86.dll"

if (-not ((Test-Path -LiteralPath $wv2CoreDll) -and (Test-Path -LiteralPath $wv2WinFormsDll) -and (Test-Path -LiteralPath $wv2LoaderX64) -and (Test-Path -LiteralPath $wv2LoaderX86))) {
    New-Item -ItemType Directory -Path $wv2ExtractDir -Force | Out-Null
    $nupkgZip = [System.IO.Compression.ZipFile]::OpenRead($wv2Nupkg)
    try {
        $extractTargets = @(
            @{ Candidates = @("lib/net462/Microsoft.Web.WebView2.Core.dll", "lib/net45/Microsoft.Web.WebView2.Core.dll"); Dest = $wv2CoreDll },
            @{ Candidates = @("lib/net462/Microsoft.Web.WebView2.WinForms.dll", "lib/net45/Microsoft.Web.WebView2.WinForms.dll"); Dest = $wv2WinFormsDll },
            @{ Candidates = @("runtimes/win-x64/native/WebView2Loader.dll"); Dest = $wv2LoaderX64 },
            @{ Candidates = @("runtimes/win-x86/native/WebView2Loader.dll"); Dest = $wv2LoaderX86 }
        )
        foreach ($t in $extractTargets) {
            $entry = $null
            foreach ($cand in $t.Candidates) {
                $entry = $nupkgZip.GetEntry($cand)
                if ($null -ne $entry) { break }
            }
            if ($null -eq $entry) {
                throw ("Missing entry in WebView2 nupkg: " + ($t.Candidates -join ", "))
            }
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $t.Dest, $true)
        }
    } finally {
        $nupkgZip.Dispose()
    }
}

$icoPath = Join-Path $cacheDir "app.ico"
Write-TextbookIcon -IcoPath $icoPath

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc)) {
    throw "C# compiler not found at $csc"
}
$programCsPath = Join-Path $PSScriptRoot "Program.cs"

if ($StubOnly) {
    $stubOutPath = Join-Path $PSScriptRoot "launcher-stub.exe"
    $stubRspPath = Join-Path $cacheDir "stub.rsp"
    $stubLogPath = Join-Path $cacheDir "stub-csc.log"
    $stubRspLines = @(
        "/nologo",
        "/target:winexe",
        "/platform:anycpu",
        "/optimize+",
        "/utf8output",
        "/out:`"$stubOutPath`"",
        "/win32icon:`"$icoPath`"",
        "/r:System.dll",
        "/r:System.Core.dll",
        "/r:System.Drawing.dll",
        "/r:System.Windows.Forms.dll",
        "/r:System.IO.Compression.dll",
        "/r:System.IO.Compression.FileSystem.dll",
        "/r:`"$wv2CoreDll`"",
        "/r:`"$wv2WinFormsDll`"",
        "/resource:`"$wv2CoreDll`",wv2_core.dll",
        "/resource:`"$wv2WinFormsDll`",wv2_winforms.dll",
        "/resource:`"$wv2LoaderX64`",wv2_loader_x64.dll",
        "/resource:`"$wv2LoaderX86`",wv2_loader_x86.dll",
        "`"$programCsPath`""
    )
    [System.IO.File]::WriteAllText($stubRspPath, ($stubRspLines -join "`r`n"), $utf8Bom)
    Write-Host "Compiling launcher-stub.exe ..."
    $stubProc = Start-Process -FilePath $csc -ArgumentList "@`"$stubRspPath`"" -Wait -NoNewWindow -PassThru -RedirectStandardOutput $stubLogPath
    if (Test-Path -LiteralPath $stubLogPath) {
        $stubLog = [System.IO.File]::ReadAllText($stubLogPath, [System.Text.Encoding]::UTF8)
        if (-not [string]::IsNullOrWhiteSpace($stubLog)) { Write-Host $stubLog }
    }
    if ($stubProc.ExitCode -ne 0) {
        throw "csc.exe (stub) failed with exit code $($stubProc.ExitCode)"
    }
    $stubInfo = Get-Item -LiteralPath $stubOutPath
    Write-Host ("STUB BUILD SUCCESS: {0} ({1:N2} MB)" -f $stubInfo.FullName, ($stubInfo.Length / 1MB))
    exit 0
}

# 2. Build offline-data.json from Firestore (or provided snapshot file)
$offlineDataObj = $null
if (-not [string]::IsNullOrWhiteSpace($OfflineSnapshotPath)) {
    Write-Host "Using provided offline snapshot: $OfflineSnapshotPath"
    $rawSnap = [System.IO.File]::ReadAllText($OfflineSnapshotPath, [System.Text.Encoding]::UTF8)
    $offlineDataObj = $rawSnap | ConvertFrom-Json
} else {
    $firestoreUrl = "https://firestore.googleapis.com/v1/projects/dangjin-c9514/databases/(default)/documents/textbooks"
    Write-Host "Fetching Firestore snapshot from $firestoreUrl ..."
    $resp = Invoke-RestMethod -Uri $firestoreUrl -Method Get
    $booksMap = [ordered]@{}
    if ($resp -and $resp.documents) {
        foreach ($doc in $resp.documents) {
            $bookId = ($doc.name -split "/")[-1]
            $bookObj = [ordered]@{}
            if ($doc.fields) {
                foreach ($prop in $doc.fields.PSObject.Properties) {
                    $bookObj[$prop.Name] = ConvertFrom-FirestoreValue $prop.Value
                }
            }
            $booksMap[$bookId] = $bookObj
        }
    }
    $offlineDataObj = [ordered]@{
        exportedAt = (Get-Date).ToUniversalTime().ToString("o")
        books = $booksMap
    }
}

$offlineJson = $offlineDataObj | ConvertTo-Json -Depth 20
$parsedCheck = $offlineJson | ConvertFrom-Json
if (-not $parsedCheck.books -or -not $parsedCheck.books.'dangjin-2026') {
    throw "offline-data.json validation failed: 'dangjin-2026' book entry is missing."
}
$dj = $parsedCheck.books.'dangjin-2026'
if (-not $dj.hotspots -or $dj.hotspots.Count -le 0) {
    throw "offline-data.json validation failed: 'dangjin-2026' hotspots are empty."
}
if (-not $dj.activePages -or $dj.activePages.Count -le 0) {
    throw "offline-data.json validation failed: 'dangjin-2026' activePages are empty."
}
if ($dj.activePages[0] -isnot [int] -and $dj.activePages[0] -isnot [long]) {
    throw "offline-data.json validation failed: activePages[0] is not numeric."
}
Write-Host ("Snapshot verified: dangjin-2026 | hotspots={0} | toc={1} | activePages={2}" -f $dj.hotspots.Count, $dj.tocItems.Count, $dj.activePages.Count)

# 3. Stage offline webroot (without modifying repo root files)
if (Test-Path -LiteralPath $stageDir) {
    Remove-Item -LiteralPath $stageDir -Recurse -Force
}
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageDir "books") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageDir "vendor\pdfjs") -Force | Out-Null

foreach ($f in @("index.html", "styles.css", "app.js", "favicon.svg", "sample-data.js")) {
    Copy-Item -LiteralPath (Join-Path $repoRoot $f) -Destination (Join-Path $stageDir $f) -Force
}

$booksSrc = Join-Path $repoRoot "books"
Get-ChildItem -LiteralPath $booksSrc -File | Where-Object { $_.Name -match "\.(pdf|qr\.json)$" } | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $stageDir ("books\" + $_.Name)) -Force
}

Copy-Item -LiteralPath (Join-Path $PSScriptRoot "offline-firebase-service.js") -Destination (Join-Path $stageDir "firebase-service.js") -Force
Copy-Item -LiteralPath $pdfMinJs -Destination (Join-Path $stageDir "vendor\pdfjs\pdf.min.js") -Force
Copy-Item -LiteralPath $pdfWorkerJs -Destination (Join-Path $stageDir "vendor\pdfjs\pdf.worker.min.js") -Force
[System.IO.File]::WriteAllText((Join-Path $stageDir "offline-data.json"), $offlineJson, $utf8NoBom)

# Patch staged index.html
$stageIndexPath = Join-Path $stageDir "index.html"
$indexText = [System.IO.File]::ReadAllText($stageIndexPath, [System.Text.Encoding]::UTF8)
$indexText = $indexText -replace "https://cdnjs\.cloudflare\.com/ajax/libs/pdf\.js/3\.11\.174/pdf\.min\.js", "./vendor/pdfjs/pdf.min.js"
$indexText = [System.Text.RegularExpressions.Regex]::Replace($indexText, "(?im)^\s*<link[^>]+fonts\.(googleapis|gstatic)\.com[^>]*>\r?\n?", "")
$indexText = [System.Text.RegularExpressions.Regex]::Replace($indexText, "(?im)^\s*<script[^>]+firebase-config\.js[^>]*></script>\r?\n?", "")
$indexText = $indexText -replace "</head>", "  <style>#enterEditorBtn { display: none !important; }</style>`r`n</head>"
[System.IO.File]::WriteAllText($stageIndexPath, $indexText, $utf8NoBom)

# Patch staged app.js
$stageAppPath = Join-Path $stageDir "app.js"
$appText = [System.IO.File]::ReadAllText($stageAppPath, [System.Text.Encoding]::UTF8)
$appText = $appText -replace "https://cdnjs\.cloudflare\.com/ajax/libs/pdf\.js/3\.11\.174/pdf\.worker\.min\.js", "./vendor/pdfjs/pdf.worker.min.js"
[System.IO.File]::WriteAllText($stageAppPath, $appText, $utf8NoBom)

# Verify zero external CDN/Google Font/Firebase SDK refs remain in staged bundle
foreach ($chkFile in @("index.html", "app.js", "firebase-service.js")) {
    $chkContent = [System.IO.File]::ReadAllText((Join-Path $stageDir $chkFile), [System.Text.Encoding]::UTF8)
    if ($chkContent -match "cdnjs\.cloudflare\.com|fonts\.googleapis\.com|gstatic\.com") {
        throw "Offline staging check failed: external CDN/Firebase reference still present in $chkFile"
    }
}

# 4. Pack webroot.zip (Store/NoCompression for .pdf, Optimal for everything else)
$webrootZipPath = Join-Path $cacheDir "webroot.zip"
if (Test-Path -LiteralPath $webrootZipPath) {
    Remove-Item -LiteralPath $webrootZipPath -Force
}

$zip = [System.IO.Compression.ZipFile]::Open($webrootZipPath, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    $stagePrefixLen = $stageDir.TrimEnd('\').Length + 1
    Get-ChildItem -LiteralPath $stageDir -Recurse -File | ForEach-Object {
        $rel = $_.FullName.Substring($stagePrefixLen).Replace('\', '/')
        $level = if ($_.Extension -ieq ".pdf") {
            [System.IO.Compression.CompressionLevel]::NoCompression
        } else {
            [System.IO.Compression.CompressionLevel]::Optimal
        }
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $rel, $level) | Out-Null
    }
} finally {
    $zip.Dispose()
}

# 5. Compile Program.cs into single portable EXE
$outExePath = Join-Path $distDir $OutputName
$rspPath = Join-Path $cacheDir "build.rsp"
$cscLogPath = Join-Path $cacheDir "csc.log"

$rspLines = @(
    "/nologo",
    "/target:winexe",
    "/platform:anycpu",
    "/optimize+",
    "/utf8output",
    "/out:`"$outExePath`"",
    "/win32icon:`"$icoPath`"",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.IO.Compression.dll",
    "/r:System.IO.Compression.FileSystem.dll",
    "/r:`"$wv2CoreDll`"",
    "/r:`"$wv2WinFormsDll`"",
    "/resource:`"$webrootZipPath`",webroot.zip",
    "/resource:`"$wv2CoreDll`",wv2_core.dll",
    "/resource:`"$wv2WinFormsDll`",wv2_winforms.dll",
    "/resource:`"$wv2LoaderX64`",wv2_loader_x64.dll",
    "/resource:`"$wv2LoaderX86`",wv2_loader_x86.dll",
    "`"$programCsPath`""
)
[System.IO.File]::WriteAllText($rspPath, ($rspLines -join "`r`n"), $utf8Bom)

Write-Host "Compiling $OutputName ..."
$proc = Start-Process -FilePath $csc -ArgumentList "@`"$rspPath`"" -Wait -NoNewWindow -PassThru -RedirectStandardOutput $cscLogPath
if (Test-Path -LiteralPath $cscLogPath) {
    $logText = [System.IO.File]::ReadAllText($cscLogPath, [System.Text.Encoding]::UTF8)
    if (-not [string]::IsNullOrWhiteSpace($logText)) {
        Write-Host $logText
    }
}
if ($proc.ExitCode -ne 0) {
    throw "csc.exe failed with exit code $($proc.ExitCode)"
}

$exeInfo = Get-Item -LiteralPath $outExePath
Write-Host ("BUILD SUCCESS: {0} ({1:N2} MB)" -f $exeInfo.FullName, ($exeInfo.Length / 1MB))
