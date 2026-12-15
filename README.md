# MabiStonks

Track your Mabinogi auction listings, sales, and income across characters. Search observed inventories and see which listings are close to expiring.

## Get started

1. Start Airgetlam capture and open **MabiStonks.exe**.
2. Launch through Nuadha to use its selected server, or enter the Airgetlam URL and click **Connect**. The local WSL viewer uses `http://127.0.0.1:18317`.
3. Open your listings in the game, then select a tracked character or **All**.

The app shows the last listings Airgetlam observed. Sales can be missing during gaps in capture. Countdown estimates need the server time zone configured in Airgetlam.

Requires Windows and the .NET 11 Desktop Runtime. To build with the .NET 11 SDK, run `dotnet build MabiStonks.csproj -c Release`.
