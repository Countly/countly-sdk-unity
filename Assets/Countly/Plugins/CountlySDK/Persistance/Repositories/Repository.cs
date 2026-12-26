using System;
using System.Collections.Generic;
using System.Linq;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Persistance.Entities;
using Plugins.iBoxDB;
using UnityEngine;

namespace Plugins.CountlySDK.Persistance.Repositories
{
    public abstract class Repository<TEntity, TModel> where TEntity : class, IEntity, new() where TModel : IModel
    {
        // Null for a queue that exists only in memory
        private readonly Dao<TEntity> _dao;
        private readonly CountlyLogHelper Log;

        // The requests are sent, and removed, on another thread than the one that adds new ones
        private readonly object _lock = new object();

        protected Repository(Dao<TEntity> dao, CountlyLogHelper log)
        {
            _dao = dao;
            this.Log = log;
        }

        internal Queue<TModel> Models { get; } = new Queue<TModel>();

        internal int Count => Models.Count;

        public virtual void Initialize()
        {
            RefreshMemoryCache();
        }

        public virtual bool Enqueue(TModel model)
        {
            Log.Verbose("[Repository] Enqueue, TModel: " + model);

            if (!ValidateModelBeforeEnqueue(model)) {
                return false;
            }

            lock (_lock) {
                Models.Enqueue(model);
                return _dao == null || _dao.Save(ConvertModelToEntity(model));
            }
        }

        /// <summary>
        /// Moves the models of a queue in memory behind the ones of this queue, and stores them in one write. When there are
        /// more than the limit, the oldest ones go.
        /// </summary>
        /// <param name="other">the queue in memory, which is empty after this</param>
        /// <param name="limit">the most models that this queue can have</param>
        /// <returns>number of models that did not fit</returns>
        internal int TakeOver(Repository<TEntity, TModel> other, int limit)
        {
            lock (_lock) {
                int excess = Math.Max(0, Count + other.Count - limit);
                int removed = Math.Min(excess, Count);
                DequeueMany(removed);
                removed += other.RemoveOldest(excess - removed);

                TModel[] models = other.Snapshot();
                other.Clear();
                foreach (TModel model in models) {
                    Models.Enqueue(model);
                }

                List<TEntity> entities = models.Select(ConvertModelToEntity).ToList();
                if (!_dao.SaveMany(entities)) {
                    foreach (TEntity entity in entities) {
                        _dao.Save(entity);
                    }
                }

                return removed;
            }
        }

        public virtual TModel Dequeue()
        {
            TModel model;
            lock (_lock) {
                model = Models.Dequeue();
                _dao?.Remove(model.Id);
            }

            Log.Verbose("[Repository] Dequeue, TModel: " + model.ToString());
            return model;
        }

        /// <summary>
        /// Returns the models that are in the queue now, the oldest one first.
        /// </summary>
        internal TModel[] Snapshot()
        {
            lock (_lock) {
                return Models.ToArray();
            }
        }

        /// <summary>
        /// Whether a model is the oldest one in the queue.
        /// </summary>
        internal bool IsFirst(TModel model)
        {
            lock (_lock) {
                return Models.Count > 0 && ReferenceEquals(Models.Peek(), model);
            }
        }

        /// <summary>
        /// Removes a model, unless it is not the oldest one in the queue any more.
        /// </summary>
        /// <returns>whether the model was removed</returns>
        internal bool RemoveFirst(TModel model)
        {
            lock (_lock) {
                if (!IsFirst(model)) {
                    return false;
                }

                Dequeue();
                return true;
            }
        }

        /// <summary>
        /// Removes the oldest models. Another thread can have removed some of them already, so there can be fewer.
        /// </summary>
        /// <returns>number of removed models</returns>
        internal int RemoveOldest(int count)
        {
            lock (_lock) {
                int removed = 0;
                while (removed < count && Models.Count > 0) {
                    Dequeue();
                    removed++;
                }

                return removed;
            }
        }

        /// <summary>
        /// Removes the oldest models from memory and from the database.
        /// </summary>
        /// <param name="count">number of models to remove</param>
        internal void DequeueMany(int count)
        {
            lock (_lock) {
                List<long> ids = new List<long>(count);
                for (int i = 0; i < count; i++) {
                    ids.Add(Models.Dequeue().Id);
                }

                if (_dao != null && !_dao.RemoveMany(ids)) {
                    foreach (long id in ids) {
                        _dao.Remove(id);
                    }
                }
            }
        }

        public virtual bool Update(TModel model)
        {
            return _dao == null || _dao.Update(ConvertModelToEntity(model));
        }

        public virtual void RefreshMemoryCache()
        {
            Models.Clear();

            List<TEntity> entities = _dao.LoadAll();
            foreach (TEntity entity in entities) {
                TModel model = ReadRow(entity);
                if (model == null || !ValidateModelBeforeEnqueue(model)) {
                    continue;
                }

                // Log.Verbose("[Repository] Loaded model: " + model.ToString());

                Models.Enqueue(model);
            }
            Log.Verbose("[Repository] Loaded entities of type " + typeof(TEntity).Name + " from db:" + entities.Count);
        }

        /// <summary>
        /// Converts a stored row. A damaged one is removed, so that it does not keep the SDK from using the others.
        /// </summary>
        /// <returns>the model, or null when the row is damaged</returns>
        private TModel ReadRow(TEntity entity)
        {
            TModel model = default;
            try {
                model = ConvertEntityToModel(entity);
            } catch (Exception ex) {
                Log.Warning($"[Repository] ReadRow, a stored row of type [{typeof(TEntity).Name}] cannot be read and is removed: [{ex.Message}]");
            }

            if (model == null && entity != null) {
                _dao.Remove(entity.GetId());
            }

            return model;
        }

        /// <summary>
        /// Should only be used for migration or tests
        /// </summary>
        /// <param name="model"></param>
        /// <returns></returns>
        public virtual void DeleteEntry(TModel model)
        {
            _dao.Remove(model.Id);
            Log.Verbose("[Repository] DeleteEntry, TModel: " + model.ToString());
        }


        public virtual void Clear()
        {
            lock (_lock) {
                Models.Clear();
                _dao?.RemoveAll();
            }
        }

        /// <summary>
        /// Removes the models that match the condition from memory and from the database. The others keep their order.
        /// </summary>
        /// <returns>number of removed models</returns>
        internal int RemoveWhere(Func<TModel, bool> match)
        {
            lock (_lock) {
                TModel[] models = Models.ToArray();
                Models.Clear();

                int removed = 0;
                foreach (TModel model in models) {
                    if (match(model)) {
                        _dao?.Remove(model.Id);
                        removed++;
                    } else {
                        Models.Enqueue(model);
                    }
                }

                return removed;
            }
        }

        protected abstract TModel ConvertEntityToModel(TEntity entity);
        protected abstract TEntity ConvertModelToEntity(TModel model);

        protected long GenerateNewId()
        {
            return _dao.GenerateNewId();
        }

        protected abstract bool ValidateModelBeforeEnqueue(TModel model);
    }
}
