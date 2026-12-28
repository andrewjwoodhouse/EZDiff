# Contributing to EZDiff

Thank you for your interest in contributing to **EZDiff**! Contributions of bug reports, feature requests, documentation improvements, and pull requests are all welcome.

## Development Prerequisites

- Windows 10 (1809 / 17763+) or Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Visual Studio 2022/2026 (with the **Windows application development** workload) or the .NET CLI

## Building Locally

```powershell
# Restore & build Debug (x64)
dotnet build EZDiff.csproj -c Debug -p:Platform=x64

# Build release artifacts (publish\EZDiff.exe, publish\EZDiff-Setup-1.0.0-x64.exe, and publish\Samples\)
.\scripts\publish-release.ps1
```

## Coding & Contribution Guidelines

1. **Zero unnecessary external dependencies**: EZDiff aims to keep core format parsers (`.docx`, `.xlsx`, `.csv`, `.zip`, images, text, binary) lightweight and built on .NET / Windows App SDK APIs.
2. **Security first**: Any parser handling untrusted files must enforce strict size limits, prohibit XML DTD/XXE processing, and guard against path traversal and stack overflow.
3. **Fluent 2 design**: Follow Windows 11 Fluent 2 design guidelines and support Light, Dark, and High Contrast themes using `ThemeDictionaries`.
4. **No compiler warnings**: Ensure `dotnet build -c Debug -p:Platform=x64` succeeds with 0 warnings and 0 errors.
5. **Licensing**: By submitting a contribution, you agree that your work will be licensed under the project's [MIT License](LICENSE.md).

## Submitting a Pull Request

1. Fork the repository and create a feature or fix branch (`git checkout -b fix/my-fix`).
2. Keep pull requests focused on a single topic.
3. Describe what changed, why, and how you tested it using the PR template.

