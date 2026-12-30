using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;

namespace AssetManagement.Repositories
{
    /// <summary>
    /// Helpers for the "save a detached object that came off the wire" shape every Upsert in this
    /// project has.
    /// </summary>
    public static class TrackedEntityExtensions
    {
        /// <summary>
        /// Detaches anything the context is already tracking that shares a key with the incoming
        /// graph, so <c>Update</c>/<c>Attach</c> can take the graph without throwing.
        ///
        /// The request that saves an employee has usually already read one: <see cref="AssetManagement.Server"/>'s
        /// CurrentEmployeeAccessor resolves the caller's own record through the same scoped
        /// DbContext on every scoped endpoint, and a repository may read the row it is about to
        /// overwrite. EF then has one instance of that key tracked, and attaching a second — the
        /// one the browser posted — throws "The instance of entity type 'X' cannot be tracked
        /// because another instance with the same key value is already being tracked", which is
        /// what surfaced in the UI as an unexplained failure to edit an Employee ID.
        ///
        /// The posted graph is the newer of the two and is the one about to be written, so the
        /// tracked copy is what gets dropped. Call this before Update/Attach, not after.
        /// </summary>
        public static void DetachTrackedGraph(this DbContext context, object? incoming)
        {
            if (context is null || incoming is null) return;
            Detach(context, incoming, new HashSet<object>(ReferenceEqualityComparer.Instance));
        }

        private static void Detach(DbContext context, object entity, HashSet<object> visited)
        {
            if (entity is null || !visited.Add(entity)) return;

            var entityType = context.Model.FindEntityType(entity.GetType());
            if (entityType is null || entityType.IsOwned()) return;

            var key = entityType.FindPrimaryKey();
            if (key is not null)
            {
                var incomingKey = KeyOf(key.Properties, entity);

                // A default key (0 / null) is a row that does not exist yet: nothing can collide
                // with it, and every unsaved sibling in the graph would look identical.
                if (incomingKey is not null)
                {
                    foreach (var tracked in context.ChangeTracker.Entries().ToList())
                    {
                        if (tracked.Metadata != entityType) continue;
                        if (ReferenceEquals(tracked.Entity, entity)) continue;

                        var trackedKey = KeyOf(key.Properties, tracked.Entity);
                        if (trackedKey is not null && trackedKey.SequenceEqual(incomingKey))
                            tracked.State = EntityState.Detached;
                    }
                }
            }

            // Children ride along on the graph and collide on their own keys, so walk them too.
            foreach (var navigation in entityType.GetNavigations())
            {
                var value = navigation.PropertyInfo?.GetValue(entity);
                if (value is null) continue;

                if (navigation.IsCollection)
                {
                    if (value is IEnumerable items)
                        foreach (var item in items.Cast<object>().ToList())
                            Detach(context, item, visited);
                }
                else
                {
                    Detach(context, value, visited);
                }
            }
        }

        /// <summary>The primary key values of <paramref name="entity"/>, or null when unset.</summary>
        private static object?[]? KeyOf(
            IReadOnlyList<Microsoft.EntityFrameworkCore.Metadata.IProperty> keyProperties, object entity)
        {
            var values = new object?[keyProperties.Count];
            for (var i = 0; i < keyProperties.Count; i++)
            {
                var value = keyProperties[i].PropertyInfo?.GetValue(entity);
                if (value is null) return null;

                // 0 is EF's "not saved yet" for the integer keys this model uses throughout.
                if (value is int and 0) return null;
                if (value is long and 0L) return null;

                values[i] = value;
            }
            return values;
        }

        /// <summary>
        /// The message worth showing for a save failure.
        ///
        /// <see cref="DbUpdateException"/>'s own message is always the same sentence — "An error
        /// occurred while saving the entity changes. See the inner exception for details." — and
        /// repositories that report <c>ex.Message</c> hand exactly that to the user, which says
        /// nothing about what went wrong. The provider's exception underneath names the constraint
        /// and the value that broke it.
        /// </summary>
        public static string Explain(this Exception ex)
        {
            if (ex is null) return "Unknown error.";

            var deepest = ex;
            while (deepest.InnerException is not null) deepest = deepest.InnerException;

            return ReferenceEquals(deepest, ex) ? ex.Message : $"{ex.Message} {deepest.Message}";
        }
    }
}
