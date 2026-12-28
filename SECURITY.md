# Security Policy

## Supported Versions

| Version | Supported |
| ------- | --------- |
| 1.0.x   | Yes       |

## Security Design

Because EZDiff inspects arbitrary user-supplied files (including compressed OpenXML documents, ZIP archives, images, and large binary files), it enforces the following safeguards:

- **XML / OpenXML (`.docx`, `.xlsx`)**: Parses XML with `DtdProcessing.Prohibit`, `XmlResolver = null`, `MaxCharactersFromEntities = 0`, bounded element recursion depth, and hard per-entry (32 MB) and cumulative archive (64 MB) decompression limits to mitigate XXE, entity expansion, and ZIP bombs.
- **ZIP Archives**: Reads central directory headers only (without decompressing archive payloads) with an entry count cap.
- **Large Text, CSV, Binary & Images**: Enforces bounded interactive memory limits while computing full-file SHA-256 hashes via streaming.
- **Setup Installer**: Validates all extracted archive entry paths against the normalized destination directory (with trailing separator) to prevent Zip Slip path traversal.

## Reporting a Vulnerability

If you discover a security vulnerability in EZDiff, please **do not** open a public issue. Instead, report it privately using **GitHub Security Advisories** ("Report a vulnerability" in the repository's **Security** tab), including:

- A description of the vulnerability and its potential impact
- Steps to reproduce or a minimal proof-of-concept file
- Affected version(s)

We will acknowledge reports promptly and coordinate a fix before public disclosure.

