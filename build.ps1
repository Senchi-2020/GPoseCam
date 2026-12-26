$env:NUGET_PACKAGES = "D:\Dev\nuget-cache"
$env:DOTNET_CLI_HOME = "D:\Dev\dotnet-home"
& "D:\Dev\dotnet10\dotnet.exe" build "$PSScriptRoot\GPoseCam.csproj" -c Release
