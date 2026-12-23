using System;
using System.Collections.Generic;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Persistance.Entities;
using Plugins.iBoxDB;
using UnityEngine;

namespace Plugins.CountlySDK.Persistance.Repositories
{
    public abstract class Repository<TEntity, TModel> where TEntity : class, IEntity, new() where TModel : IModel
    {
        private readonly Dao<TEntity> _dao;
        private readonly CountlyLogHelper Log;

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

            Models.Enqueue(model);
            TEntity entity = ConvertModelToEntity(model);
            bool res = _dao.Save(entity);

            return res;
        }

        public virtual TModel Dequeue()
        {
            TModel model = Models.Dequeue();
            _dao.Remove(model.Id);

            Log.Verbose("[Repository] Dequeue, TModel: " + model.ToString());
            return model;
        }

        /// <summary>
        /// Removes the oldest models from memory and from the database.
        /// </summary>
        /// <param name="count">number of models to remove</param>
        internal void DequeueMany(int count)
        {
            List<long> ids = new List<long>(count);
            for (int i = 0; i < count; i++) {
                ids.Add(Models.Dequeue().Id);
            }

            if (!_dao.RemoveMany(ids)) {
                foreach (long id in ids) {
                    _dao.Remove(id);
                }
            }
        }

        public virtual bool Update(TModel model)
        {
            TEntity entity = ConvertModelToEntity(model);
            return _dao.Update(entity);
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
            Models.Clear();
            _dao.RemoveAll();
        }

        /// <summary>
        /// Removes the models that match the condition from memory and from the database. The others keep their order.
        /// </summary>
        /// <returns>number of removed models</returns>
        internal int RemoveWhere(Func<TModel, bool> match)
        {
            TModel[] models = Models.ToArray();
            Models.Clear();

            int removed = 0;
            foreach (TModel model in models) {
                if (match(model)) {
                    _dao.Remove(model.Id);
                    removed++;
                } else {
                    Models.Enqueue(model);
                }
            }

            return removed;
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
