#define OtaServerPath AddBackslash(SourcePath) + "stage\update\server.txt"
#define OtaFile FileOpen(OtaServerPath)
#define OtaDefault Trim(FileRead(OtaFile))
#expr FileClose(OtaFile)
#if (Pos("https://", OtaDefault) != 1) || (Pos("'", OtaDefault) != 0)
  #error Invalid stage/update/server.txt. Set the HTTPS distribution directory before building.
#endif
#ifndef RetiredShareHash
  #define RetiredShareHash "e9145c9a68fd85574d8006b85c3c4900615494644d99f19d092405cd380eff4b"
#endif
{ Product connection configuration only. Do not change preferences or AVD data.
  Call after payload installation, and only after a successful upgrade transaction. }
function IsRetiredOfficialOtaServer(const Path: String): Boolean;
var
  Contents: AnsiString;
  Value: String;
begin
  Result := False;
  if not FileExists(Path) then Exit;
  if not LoadStringFromFile(Path, Contents) then
    RaiseException('Cannot read the installed OTA server configuration.');
  Value := Trim(String(Contents));
  { Match only the retired official capability, including its previously used
    direct-read and trailing-slash forms. Explicit custom repositories survive. }
  if Copy(Value, Length(Value) - 1, 2) = '?d' then
    Delete(Value, Length(Value) - 1, 2);
  if Copy(Value, Length(Value), 1) = '/' then
    Delete(Value, Length(Value), 1);
  Result := CompareText(GetSHA256OfString(AnsiString(Value)), '{#RetiredShareHash}') = 0;
end;

procedure ReplaceRetiredOfficialOtaServer(const Path: String);
begin
  if not IsRetiredOfficialOtaServer(Path) then Exit;
  if not SaveStringToFile(Path,
    '{#OtaDefault}' + #13#10, False) then
    RaiseException('Cannot replace the retired official OTA server configuration.');
  Log('Replaced the retired official OTA server configuration: ' + Path);
end;

procedure RepairInstalledOtaConfig(const Root: String);
begin
  ReplaceRetiredOfficialOtaServer(AddBackslash(Root) + 'update\server.txt');
  { This override takes priority over update\server.txt in the updater. }
  ReplaceRetiredOfficialOtaServer(AddBackslash(Root) + 'data\update\server.txt');
end;
