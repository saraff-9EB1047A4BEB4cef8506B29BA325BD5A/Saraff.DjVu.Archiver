# Editions and commercial support

SARAFF DjVuFolio is distributed under GNU GPL v2 or later
(`GPL-2.0-or-later`). The license permits use, study, modification and
redistribution for any purpose, including commercial. The editions therefore
differ not in software rights but in the level of support and related
services.

This document describes the offering and is not a public offer: the scope of
services, pricing and liability are fixed in the contract.

Русская версия: [commercial.md](commercial.md).

## Community

| | |
|---|---|
| Price | free |
| License | GNU GPL v2 or later (`GPL-2.0-or-later`) |
| Source code | this repository |
| Support | GitHub Issues, no guaranteed response time |
| Updates | public releases |
| Donations | welcome |

Community is the full-featured build. It has no cut-down features, license
checks or restrictions on the type of use.

## Pro Support

An annual support subscription for organizations that need predictable
response times, prioritized fixes and procurement documents.

This is a services agreement, not a software license. The software remains
under GPLv2: the customer may use the Community build without a subscription,
and fixes made under the subscription go into public releases (the customer
may receive them earlier).

### Included

- SLA for response time and priority (see the table below);
- prioritized fixes for regressions and vulnerabilities;
- prioritization of feature requests (no guarantee of delivery);
- corporate deployment artifacts: SHA-256 checksums (`SHA256SUMS.txt` in
  GitHub Releases), silent install parameters and install scripts for
  Windows/Linux, Intune/PDQ guidance; signed builds once code signing is
  enabled (see the Code signing policy in README), an SBOM once generation
  is enabled in CI;
- invoice, contract, PO, VAT ID and reverse charge, closing documents;
- named contact and an onboarding call at subscription start.

### Not included

- custom development — separate day rate;
- a guarantee that specific features will be delivered;
- support for modified builds and forks;
- indemnity by default — handled under a separate agreement;
- support for platforms not listed in README (Windows 10/11 x64 and
  Linux x64).

## SLA

| Severity | Example | Response | Target fix |
|---|---|---|---|
| P1 | crash, data loss, archive corruption, blocks work | 1 business day | workaround or patch on a commercially reasonable efforts basis |
| P2 | key feature broken, workaround exists | 3 business days | next scheduled release |
| P3 | questions, cosmetics, feature requests | 5 business days | no target date |

- Business hours: Mon–Fri, 10:00–18:00 UTC+3, excluding public holidays.
- Languages: English, Russian.
- Channel: email or the support portal specified in the contract.
- Response time is measured from receipt of the request during business hours.
- Target fixes are a commitment to use commercially reasonable efforts, not a
  guaranteed deadline.

## Supported versions

- The latest stable release and the previous minor release are supported
  (N and N-1).
- Fixes ship in the latest supported release; only security fixes and critical
  regressions are backported to N-1.
- Pre-release and RC builds, as well as modified builds, are not supported.
- Older versions are supported on a reasonable-efforts basis; upgrading to a
  supported release is recommended.
- Community support follows the same version policy.

## Support data

- Diagnostics require the `dvfolio doctor` output, error messages and
  settings files; a minimal sample archive or source pages may be requested
  when needed for reproduction.
- The `settings.json` file may contain the compression profile name, scan,
  PDF and OCR settings, the OCR language, the `tessdata` path and the last
  output directory.
- The `profiles.json` file contains user compression profiles: names,
  descriptions and parameters.
- `.djvu` archives, PDFs and images provided for reproduction may contain
  document images, a text layer, folder and file names, and outline titles.
  Where possible, send a minimal excerpt and remove personal data and
  secrets.
- Data received through support channels (email, portal) is used only to
  diagnose and fix the request, is not shared with third parties except where
  required by law, and is deleted 90 days after the request is closed.
- GitHub Issues posts and attachments are public; do not post secrets,
  personal data or the contents of working documents there.
- Remote access and screen sharing require the customer's explicit consent.
- The customer provides data voluntarily and may remove unnecessary personal
  information and secrets before sending it.
- For Pro Support, data processing is governed by the contract; for Community,
  by this section and GitHub's terms.

## Pricing

| Plan | Devices | Price |
|---|---|---|
| Small | up to 10 | USD 149 / year |
| Business | up to 50 | USD 399 / year |
| Enterprise | 50+ | on request |

One plan covers one organization; devices are counted by SARAFF DjVuFolio
installations. Plan changes are recalculated at renewal. Prices exclude taxes;
taxes are added as required by law.

## Payment and documents

- prepayment for 12 months;
- PayPal Invoicing (card or PayPal balance) or bank transfer; the invoice is
  issued manually for each contract;
- for the EU: VAT ID and reverse charge; otherwise per the contract details;
- refunds are pro-rated for the unused period if the customer terminates,
  unless the contract says otherwise;
- availability of PayPal and bank transfers depends on the seller's and
  buyer's countries of registration;
- the terms of service are fixed in the contract; paying the invoice
  constitutes acceptance;
- the organization's billing details are provided with the invoice;
- PayPal.me is used for donations only and does not pay invoices.

## How to buy

Email the contact address in the "Contact" section with your organization,
device count and desired plan. You will receive an invoice and a draft
contract.

## Liability

- the software is provided "as is" under GPLv2; no warranty of quality or
  fitness for a particular purpose is given;
- Pro Support guarantees only the response times and the scope of services
  set out in the contract;
- aggregate liability is limited to the subscription fee for the current
  period;
- governing law, jurisdiction and termination are defined by the contract
  template;
- the contract terms prevail over this document.

## Contact

Sales and support email: support.djvufolio@saraff.ru
PayPal donations: https://paypal.me/paysecam
