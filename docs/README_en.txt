==============================================================================
  EraseStand 0.9.4 (public beta)
  Free Windows tool to overwrite HDDs, SSDs and USB drives, with optional read-back verification
==============================================================================

Author   : Yuki Nakazawa
License  : MIT License (no warranty; see LICENSE.txt)
Website  : https://nkzw.jp/erasestand/
Source   : https://github.com/YukiNakazawaAnzu/EraseStand
Contact  : support@nkzw.jp, or GitHub Issues (source page above)


------------------------------------------------------------------------------
DISCLAIMER (please read)
------------------------------------------------------------------------------

- EraseStand overwrites and destroys all data on the disks you select. This cannot
  be undone.
- The software is provided "AS IS" without warranty of any kind. The author is not
  liable for any data loss, disk failure or any other damage. Use at your own risk.
- Erasure follows the Clear method of NIST SP 800-88 Rev.2, but it is not certified
  by any third party, and it does not guarantee that data can never be recovered.
- Overwriting may not reach SSD spare areas (over-provisioning) or areas hidden by
  HPA/DCO. This version does not check HPA/DCO.
- This is a public beta. Always make sure the disk holds nothing you need.
- The app asks you to accept this disclaimer every time it starts.


------------------------------------------------------------------------------
FEATURES
------------------------------------------------------------------------------

- List of physical disks (number, model, capacity, interface, status)
- Single overwrite pass: pseudo-random (default) or 0x00
- Verification: none (default, fastest), sampled (about 10%) or full read-back.
  Without verification the result is "Written (not verified)", never "Passed"
- Up to 4 disks at the same time (progress, speed, time left and stop per disk)
- Dry run (no writes; goes through selection and identity checks, only reads) - ON by default
- Logs (text and JSON Lines, with the SHA-256 of the log)
- SMART before and after erasure, and a SMART report image (PNG, 1080 px and 2x)
- Certificate: public copy (PNG/PDF, serial number and WWN hidden) and private copy
  (PDF, full identifiers)
- Optional registration of the record fingerprint with DateSealed (see below)
- Japanese and English UI


------------------------------------------------------------------------------
REQUIREMENTS
------------------------------------------------------------------------------

- Windows 10 22H2 / Windows 11, 64-bit (x64)
- Administrator rights (a User Account Control prompt appears at start)
- No .NET installation needed (the .NET 10 runtime is included)
- Targets: internal SATA HDD/SSD, NVMe SSD, USB HDD/SSD and USB flash drives


------------------------------------------------------------------------------
HOW TO USE
------------------------------------------------------------------------------

1. Unzip and put the folder in a writable place (e.g. D:\Tools\EraseStand).
   The app does not start from non-writable places such as "Program Files".
2. Run EraseStand.exe.
   Because it is not code-signed, Windows may show "Windows protected your PC" the
   first time. Click "More info" and then "Run anyway" (see "SmartScreen" below).
3. Accept the disclaimer to see the list of disks.
4. Tick "Erase" for the disks to erase (up to 4). Select a row to see its volumes.
   "Check SMART" tries to read SMART from that disk.
5. Choose the pattern and verification.
6. First keep "Dry run (no writes)" ticked and press "Erase..." to try the flow.
   To really erase, untick "Dry run".
7. On the confirmation screen, check the number, capacity, model, serial number and
   volumes carefully, then type "erase" (or 消去) by hand. Pasting is not allowed.
8. When finished, the result is shown in color (green = passed). Use "Log" for the
   log and "Certificate / SMART" for the certificate and SMART report.


------------------------------------------------------------------------------
SAFETY FEATURES
------------------------------------------------------------------------------

- System/boot disks and disks holding Windows, the page file, this app or its logs
  cannot be selected.
- iSCSI (possibly NAS LUNs), virtual disks, Storage Spaces and RAID cannot be selected.
- Disks registered with "Protect this disk" (by serial number) cannot be selected.
- Disks with NAS (Linux RAID/LVM) partitions require an extra confirmation tick.
- Right before writing, the disk list is read again and the opened disk's serial
  number, product ID, size and number are compared. If a USB re-plug changed the
  numbering, the job stops.
- If any volume cannot be locked, the job stops.


------------------------------------------------------------------------------
FILES (nothing is written to the registry or AppData)
------------------------------------------------------------------------------

Everything is created next to EraseStand.exe:
- settings.json : language, protected disks, operator name, etc.
- logs\         : erase logs (.log and .jsonl) and operations.log
- output\       : certificates, SMART reports and public records (one folder per
                  certificate number)

To uninstall, delete the folder.


------------------------------------------------------------------------------
CERTIFICATE AND SMART REPORT
------------------------------------------------------------------------------

- Public copy: serial number and WWN are hidden (default: hidden completely;
  optionally show only the last 4 characters). PNG (1080 px and 2x) and PDF.
- Private copy: PDF with full identifiers. Keep it and do not publish it.
- Public record (*_record_public.json): the values on the certificate in a fixed
  JSON form. Its SHA-256 is printed on the certificate as the record fingerprint.
- Dry-run records are labeled "Dry-run record" and are not certificates.
- Health is derived from SMART values for reference only; it is not a guarantee.
- Some USB docks/enclosures block SMART. Erasure still works in that case.


------------------------------------------------------------------------------
DATESEALED (OPTIONAL) AND NETWORK ACCESS
------------------------------------------------------------------------------

EraseStand never accesses the network except in the following case (no update checks,
no telemetry, no crash reports).

Only when you tick "Register the record fingerprint with DateSealed" on the
certificate screen and press "Yes" on the confirmation, it sends one item to
https://datesealed.com/api/v1/proofs:

  Sent    : the SHA-256 of the public record (64 hex characters) only
  Not sent: model, capacity, serial number, WWN, PC name, user name, log contents

- Under DateSealed's terms, the sender's IP address and similar data are kept on its
  server for 30 days and then archived for up to 13 months
  (https://datesealed.com/terms).
- The returned URL and QR code are printed on the certificate.
- It only shows that a record with this fingerprint existed at that time. It does
  not prove that the erasure took place or anything about the disk. DateSealed is
  not a third-party certification.
- DateSealed limits submissions to 10 per hour and 50 per day per IP address.
- Dry-run records cannot be registered.


------------------------------------------------------------------------------
SMARTSCREEN (NOT CODE-SIGNED)
------------------------------------------------------------------------------

This version is not code-signed, so Windows SmartScreen may warn you. Click
"More info" and then "Run anyway".
You can confirm that the download has not been altered by comparing its SHA-256
with the value on the website and GitHub Releases, and with its DateSealed timestamp.

  PowerShell:
    Get-FileHash .\EraseStand-0.9.4-win-x64.zip -Algorithm SHA256


------------------------------------------------------------------------------
FILES IN THIS PACKAGE
------------------------------------------------------------------------------

EraseStand.exe                 the app (single file including the .NET 10 runtime)
*_cor3.dll, D3DCompiler_47_cor3.dll  WPF native components (must stay next to the exe)
README_ja.txt / README_en.txt  this document
LICENSE.txt                    MIT License
THIRD-PARTY-NOTICES.txt        licenses of the included third-party software


------------------------------------------------------------------------------
CHANGES
------------------------------------------------------------------------------

0.9.4 (December 2026) public beta
  - Added an email contact (support@nkzw.jp). The program works the same as 0.9.3.

0.9.3 (December 2026) public beta
  - Added "no verification" and made it the default (saves about 12 hours on 8 TB).
    The result is then "Written (not verified)", and the certificate says so.

0.9.2 (November 2026) public beta (trial only, not released)
  - Fixes both jobs stopping with "identity_changed" when two disks are started at once.
    The pre-write identity checks ran at the same time and overlapping ATA IDENTIFY
    commands to the same USB bridge got no answer. Disk enumeration and ATA pass-through
    now run one at a time, and a mismatching check is retried up to 3 times, 3 seconds
    apart (it continues only on an exact match). Failure details are more specific.
  - A passed disk now shows a hint to remove it safely.

0.9.1 (November 2026) public beta (trial only, not released)
  - Reads the drive's own model and serial number through USB enclosures and docks
    (ATA IDENTIFY). Fixes both drives in a two-bay dock being excluded as "serial number
    shared". The list, logs and certificate now show the drive's own model and serial,
    and the same check is repeated right before writing.
  - Uses the rotation rate to tell HDDs from SSDs. When the type cannot be determined,
    the confirmation no longer shows the SSD warning; it says the type is unknown.
  - When disks are excluded for a shared serial number, suggests connecting one at a time.

0.9.0 (November 2026) public beta (trial only, not released)
  - First public release: overwrite and full verification, up to 4 disks at once,
    SMART report, certificate, optional DateSealed registration.
