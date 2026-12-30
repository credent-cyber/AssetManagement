using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace AssetManagement.Server.Service.ExternalApi
{
    public sealed record DocumentTicketEntry(
        int EmployeeId,
        string TypeKey,
        DateTimeOffset CreatedAtUtc,
        DateTimeOffset ExpiresAtUtc);

    public sealed record IssuedDocumentTicket(
        string Ticket,
        DateTimeOffset ExpiresAtUtc,
        int ExpiresInSeconds);

    /// <summary>
    /// Bounded, in-memory store for short-lived, single-use PDF/document view tickets.
    /// Tickets bind exclusively to an authenticated employee id and document type key,
    /// carry no predictable sequence or personal data, and are consumed atomically on first read.
    /// </summary>
    public sealed class DocumentTicketStore
    {
        public static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(60);
        public const int DefaultMaxEntries = 4096;
        public const int MaxTicketLength = 128;

        private readonly ConcurrentDictionary<string, DocumentTicketEntry> _entries = new(StringComparer.Ordinal);
        private readonly object _capacityLock = new();
        private readonly Func<DateTimeOffset> _utcNow;
        private readonly TimeSpan _ttl;
        private readonly int _maxEntries;

        public DocumentTicketStore(
            TimeSpan? ttl = null,
            int maxEntries = DefaultMaxEntries,
            Func<DateTimeOffset>? utcNow = null)
        {
            if (maxEntries <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxEntries), "Capacity must be positive.");

            var effectiveTtl = ttl ?? DefaultTtl;
            if (effectiveTtl <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(ttl), "TTL must be positive.");

            _ttl = effectiveTtl;
            _maxEntries = maxEntries;
            _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        }

        public int Count => _entries.Count;

        public IssuedDocumentTicket Issue(int employeeId, string typeKey)
        {
            if (employeeId <= 0)
                throw new ArgumentOutOfRangeException(nameof(employeeId), "Employee id must be positive.");
            if (string.IsNullOrWhiteSpace(typeKey))
                throw new ArgumentException("Document type key is required.", nameof(typeKey));

            var now = _utcNow();
            var expiresAt = now.Add(_ttl);
            var entry = new DocumentTicketEntry(employeeId, typeKey, now, expiresAt);

            lock (_capacityLock)
            {
                PurgeExpiredLocked(now);
                if (_entries.Count >= _maxEntries)
                {
                    EvictOldestLocked(_entries.Count - _maxEntries + 1);
                }

                string ticket;
                do
                {
                    ticket = GenerateRandomTicket();
                } while (!_entries.TryAdd(ticket, entry));

                var ttlSeconds = Math.Max(1, (int)Math.Ceiling(_ttl.TotalSeconds));
                return new IssuedDocumentTicket(ticket, expiresAt, ttlSeconds);
            }
        }

        public bool TryConsume(string? ticket, out DocumentTicketEntry? entry)
        {
            entry = null;
            if (string.IsNullOrWhiteSpace(ticket) || ticket.Length > MaxTicketLength)
                return false;

            if (!_entries.TryRemove(ticket, out var removed))
                return false;

            var now = _utcNow();
            if (now > removed.ExpiresAtUtc)
                return false;

            entry = removed;
            return true;
        }

        private void PurgeExpiredLocked(DateTimeOffset now)
        {
            foreach (var kvp in _entries)
            {
                if (now > kvp.Value.ExpiresAtUtc)
                {
                    _entries.TryRemove(kvp.Key, out _);
                }
            }
        }

        private void EvictOldestLocked(int countToEvict)
        {
            if (countToEvict <= 0) return;

            var oldestKeys = _entries
                .OrderBy(kvp => kvp.Value.CreatedAtUtc)
                .ThenBy(kvp => kvp.Value.ExpiresAtUtc)
                .Take(countToEvict)
                .Select(kvp => kvp.Key)
                .ToList();

            foreach (var key in oldestKeys)
            {
                _entries.TryRemove(key, out _);
            }
        }

        private static string GenerateRandomTicket()
        {
            Span<byte> bytes = stackalloc byte[32];
            RandomNumberGenerator.Fill(bytes);
            return Convert.ToBase64String(bytes)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }
    }
}
