# 002 — Run xUnit with Microsoft Testing Platform

The project targets .NET 10 and uses xUnit v3. The xUnit 4.x package for that framework integrates Microsoft Testing Platform, which no longer supports running through the VSTest target on .NET 10.

Select Microsoft Testing Platform in `global.json` and use its native `dotnet test` integration. Add the MTP-compatible coverage extension when measuring parser and Application coverage. Keep the same runner in developer and CI environments. [xUnit Microsoft Testing Platform documentation](https://xunit.net/docs/getting-started/v3/microsoft-testing-platform)
