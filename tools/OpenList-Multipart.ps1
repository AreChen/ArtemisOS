# Requires the publisher's authenticated, non-redirecting HttpClient and verified account scope.
function Invoke-ArtifactUploadRequest([string]$Action, [hashtable]$Headers, [byte[]]$Buffer, [int]$Length) {
    $method = if ($Action -eq 'chunk') { [Net.Http.HttpMethod]::Put } else { [Net.Http.HttpMethod]::Post }
    $request = [Net.Http.HttpRequestMessage]::new($method, "$script:ServerOrigin/api/fs/multipart/$Action")
    try {
        [void]$request.Headers.TryAddWithoutValidation('Authorization', $script:ApiToken)
        foreach ($header in $Headers.GetEnumerator()) {
            [void]$request.Headers.TryAddWithoutValidation($header.Key, [string]$header.Value)
        }
        if ($null -ne $Buffer) {
            $request.Content = [Net.Http.ByteArrayContent]::new($Buffer, 0, $Length)
            $request.Content.Headers.ContentType = [Net.Http.Headers.MediaTypeHeaderValue]::new('application/octet-stream')
        }
        try { $response = $http.SendAsync($request).GetAwaiter().GetResult() }
        catch { throw [IO.IOException]::new("OpenList multipart $Action connection failed.") }
        try {
            if (!$response.IsSuccessStatusCode) { throw "OpenList multipart $Action returned HTTP $([int]$response.StatusCode)." }
            return ($response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json -ErrorAction Stop)
        } finally { $response.Dispose() }
    } finally { $request.Dispose() }
}

function Send-ArtifactInChunks([string]$Path, [string]$RemotePath, [long]$Bytes, [string]$Hash) {
    $encodedPath = '/' + (($RemotePath.TrimStart('/').Split('/') | ForEach-Object { [uri]::EscapeDataString($_) }) -join '/')
    $init = Invoke-ArtifactUploadRequest 'init' @{
        'File-Path' = $encodedPath; 'X-File-Size' = $Bytes; 'X-File-Sha256' = $Hash
        'X-Chunk-Size' = 10MB; 'Overwrite' = 'false'
    } $null 0
    if ($init.code -ne 200 -or !$init.data) { throw "OpenList multipart init failed (API $($init.code))." }
    $session = $init.data
    if ($session.upload_id -notmatch '^[0-9a-f-]{36}$' -or [long]$session.size -ne $Bytes -or
        $session.state -cnotin 'receiving','completed' -or [int]$session.chunk_size -lt 1MB -or
        [int]$session.chunk_size -gt 10MB -or [int]$session.total_chunks -ne [Math]::Ceiling($Bytes / [long]$session.chunk_size) -or
        [int]$session.frontier -lt 0 -or [int]$session.frontier -gt [int]$session.total_chunks) {
        throw 'Invalid OpenList multipart session.'
    }
    $chunkSize = [int]$session.chunk_size
    $chunkCount = [int]$session.total_chunks
    $headers = @{'X-Upload-Id' = $session.upload_id}
    $file = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    $buffer = [byte[]]::new($chunkSize)
    try {
        $file.Position = [Math]::Min($Bytes, [long]$session.frontier * $chunkSize)
        for ($index = [int]$session.frontier; $index -lt $chunkCount; $index++) {
            $length = [int][Math]::Min([long]$chunkSize, $Bytes - $file.Position)
            $read = 0
            while ($read -lt $length) {
                $count = $file.Read($buffer, $read, $length - $read)
                if ($count -eq 0) { throw 'Installer changed during upload.' }
                $read += $count
            }
            $headers['X-Chunk-Index'] = $index
            for ($attempt = 1; $attempt -le 8; $attempt++) {
                try { $result = Invoke-ArtifactUploadRequest 'chunk' $headers $buffer $length }
                catch [IO.IOException] {
                    if ($attempt -eq 8) { throw }
                    Start-Sleep -Seconds 2
                    continue
                }
                if ($result.code -eq 200) { break }
                if ($result.code -notin 409,429 -or $attempt -eq 8) {
                    throw "OpenList multipart chunk $index failed (API $($result.code))."
                }
                Start-Sleep -Seconds 2
            }
            if (($index + 1) % 10 -eq 0 -or $index + 1 -eq $chunkCount) {
                Write-Host "OpenList chunks accepted: $($index + 1)/$chunkCount ($RemotePath)"
            }
        }
    } finally { $file.Dispose() }
    $complete = Invoke-ArtifactUploadRequest 'complete' $headers $null 0
    if ($complete.code -ne 200 -or !$complete.data -or $complete.data.state -cne 'completed' -or
        [long]$complete.data.received_bytes -ne $Bytes) { throw "OpenList multipart upload did not complete (API $($complete.code))." }
}
