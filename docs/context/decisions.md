# Decisions

## 0001 - Local-First Personal Tool

PrsMon starts as a local-first personal tool. The PC is the source of truth. The phone can cache readings while offline and sync later.

Reason: personal health data should not require a cloud account for the first useful version.

## 0002 - MAUI Android Companion, WPF Desktop

The first implementation uses a WPF desktop app and a MAUI Android companion.

Reason: WPF matches the author's existing .NET/WPF background and existing repository design references. MAUI gives a .NET path to Android camera/OCR and can be replaced by a native Android companion later if needed.

## 0003 - Google ML Kit For First OCR

The mobile companion should use Google ML Kit text recognition first.

Reason: it supports on-device OCR on Android and avoids building a model before there is a dataset of the author's monitor photos.

## 0004 - SQLite Before NoSQL

Use SQLite for MVP storage on both desktop and mobile outbox.

Reason: readings are structured records with clear timestamps and simple query patterns. A document store or vector database is unnecessary until future analytics prove otherwise.

## 0005 - Photos Are Files

Source photos are stored as files, not database blobs.

Reason: photos are easier to inspect, backup, deduplicate by hash, and keep out of git.

## 0006 - File-Based Sync on Largest Drive (E:\)

Our "virtual cloud" synchronization is designed around a dedicated folder on the system's largest disk (`E:\Health\PrsMonCloud`).

Reason: Rather than maintaining complex HTTP APIs, discovery services, or cloud-hosted database pipelines, we utilize a local/network synchronized directory (`E:\Health\PrsMonCloud` with 3.0 TB of available space). File synchronization tools (like Syncthing, OneDrive, or local NAS shares) handle the phone-to-PC file transfer. The desktop app simply watches this directory using a `FileSystemWatcher` and imports incoming readings and photos.
