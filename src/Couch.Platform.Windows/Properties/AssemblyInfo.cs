using System.Runtime.Versioning;

// Everything in this project calls Windows. Marking the assembly keeps the platform analyzer
// quiet here while the project still targets plain net10.0, so the cross-platform Shell can
// keep referencing it.
[assembly: SupportedOSPlatform("windows10.0.17763")]
