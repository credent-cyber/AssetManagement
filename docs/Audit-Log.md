# Audit log

**Users & Access → Audit Log** (`/audit-log`), for roles granted `admin.audit`. Full-access roles
receive it automatically on the next start.

## What is recorded

- **Every add, edit and delete a request makes**, in either database (`AppDbContext` and
  `AuthDbContext`), whether it came from the web app, the mobile app, the partner API or a public
  link such as the candidate's onboarding form. Nothing has to opt in: a new table is logged the
  day it is added.
- **For an edit, each field that changed, from what to what.** Repositories that save a posted
  form with `Update()` give EF no old values, so the log reads them back from the database first
  and lists only fields that really differ. A save that changes nothing is not logged.
- **Sign-ins, refused sign-ins (with the reason and the address that was tried) and sign-outs**,
  on the web (password and Microsoft) and in the mobile app.
- Who (the employee's name when the account belongs to one, and the login), when (IST), from
  which channel, and the IP address.

## What is not

- **Background jobs.** They run with no request, so nobody is doing anything; only what people do
  is logged.
- **Bookkeeping rows**: the log itself, notifications, refresh and push tokens, announcement read
  receipts, Identity tokens (`AuditDescriber.Excluded`).
- **Side-effect columns** such as concurrency tokens, normalised names, lockout counters and
  "last modified" stamps (`AuditDescriber.Ignored`).
- **Changes in a transaction that never commits.** They are held until the transaction commits
  and dropped otherwise.

## Sensitive values

Identity numbers (Aadhaar, PAN, UAN, passport), bank account details and IFSC, passwords, hashes,
tokens and secrets, salary and every amount on a payroll record, and settings whose key looks
secret are logged as changed but show `(hidden)` instead of their values
(`AuditDescriber.IsSensitive`). The match is on the property name, so a new column named like one
of these is hidden without anyone having to remember.

## How it works

`Server/Modules/Audit`:

- `AuditSaveChangesInterceptor` and `AuditTransactionInterceptor` sit on both DbContexts
  (`Program.cs`) and hand each save to the request's `AuditTrail`.
- `AuditTrail` (scoped) collects entries while the request runs. `UseAuditTrail` saves them when
  the request ends, through a DbContext of its own, so an audit row is never part of someone
  else's save and a failure to write the log never fails the request.
- `AuditLogController` (`api/audit-log`) only reads. Nothing edits or deletes an entry.

There is no retention limit yet; every entry is kept.
