# Privacy statement: Budget for Windows

**Last updated: 24 December 2026**

Budget is a personal budgeting app. It runs on your own PC, and everything it
knows about you stays there. There is no Budget server and no Budget account.

## Who is responsible

You are. Each person who uses Budget registers it with Enable Banking under their
own name, links their own accounts, and keeps the data on their own PC. The
developer receives nothing and cannot see any of it.

## What it reads

With your consent, given at your bank, and through Enable Banking as the licensed
account information service provider:

- account identifiers, names, types and currency
- balances
- transactions: dates, amounts, names of the other party, references

It never sees your bank username, password or codes: you log in on your bank's
own page. It cannot move money or change anything at your bank.

## Where it is kept

In a database file in your Windows user folder. Your Enable Banking application
ID and key are kept beside it, encrypted by Windows for your account.

## Where it is sent

Budget contacts `api.enablebanking.com`, to ask for access and to fetch your
accounts and transactions. Nothing else: no analytics, no crash reports, no
advertising. After you log in at your bank, your browser passes through a small
page at `giatrgio.github.io/budget-auth` that hands the bank's one-time code back
to the app. That page is hosted by GitHub, stores nothing, and the code is of no
use without the key on your PC.

Enable Banking and your bank handle your data under their own privacy policies.

## How long

Until you delete it. Disconnecting a bank ends the consent and deletes that
bank's accounts and transactions from your PC. Deleting the folder
`%LOCALAPPDATA%\Budget` removes everything. You can also withdraw consent at your
bank at any time. Most banks end it by themselves after 180 days.

## Changes

If the way Budget handles data changes, this page changes with it.
