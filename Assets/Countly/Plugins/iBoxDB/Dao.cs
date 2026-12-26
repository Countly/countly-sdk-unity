using iBoxDB.LocalServer;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Persistance.Entities;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Plugins.iBoxDB
{
    public class Dao<TEntity> where TEntity : class, IEntity, new()
    {
        protected readonly AutoBox Auto;
        protected readonly string Table;
        private readonly CountlyLogHelper Log;

        public Dao(AutoBox auto, string table, CountlyLogHelper log)
        {
            Auto = auto;
            Table = table;
            Log = log;
        }

        public bool Save(TEntity entity)
        {
            try {
                bool insertionResult = Auto.Insert(Table, entity);
                if (!insertionResult) {
                    Log.Info("[Dao] Save: Auto.Insert result: [" + insertionResult + "]");
                }
                return insertionResult;
            } catch (Exception ex) {
                Log.Error("[Dao] Save: Couldn't complete db operation, [" + ex.Message + "]");
            }

            return false;
        }

        public bool Update(TEntity entity)
        {
            try {
                bool updateResult = Auto.Update(Table, entity);
                if (!updateResult) {
                    Log.Info("[Dao] Update: Auto.Update result: [" + updateResult + "]");
                }
                return updateResult;
            } catch (Exception ex) {
                Log.Error("[Dao] Update: Couldn't complete db operation, [" + ex.Message + "]");
            }

            return false;
        }

        public List<TEntity> LoadAll()
        {
            List<TEntity> result = new List<TEntity>();
            try {
                result = Auto.Select<TEntity>("from " + Table + " order by Id asc");
                if (result.Count == 0) {
                    Log.Info("[Dao] LoadAll: Auto.Select result: [" + string.Join(", ", result) + "]");
                }
                return result;
            } catch (Exception ex) {
                Log.Error("[Dao] LoadAll: Couldn't complete db operation, [" + ex.Message + "]");
            }

            return result;
        }

        public void Remove(params object[] key)
        {
            try {
                bool deletionResult = Auto.Delete(Table, key);
                if (!deletionResult) {
                    Log.Info("[Dao] Remove: Auto.Delete result: [" + deletionResult + "]");
                }
            } catch (Exception ex) {
                Log.Error("[Dao] Remove: Couldn't complete db operation, [" + ex.Message + "]");
            }
        }

        public void RemoveAll()
        {
            try {
                List<TEntity> list = Auto.Select<TEntity>("from " + Table);
                if (list.Count == 0) {
                    Log.Info("[Dao] RemoveAll: Auto.Select result: [" + string.Join(", ", list) + "]");
                }
                foreach (TEntity entity in list) {
                    bool deletionResult = Auto.Delete(Table, entity.GetId());
                    if (!deletionResult) {
                        Log.Info("[Dao] RemoveAll: Auto.Delete result: [" + deletionResult + "]");
                    }
                }
            } catch (Exception ex) {
                Log.Error("[Dao] RemoveAll: Couldn't complete db operation, [" + ex.Message + "]");
            }
        }

        /// <summary>
        /// Saves entities in one transaction, so that either all of them are stored or none.
        /// </summary>
        /// <param name="entities">the entities to save</param>
        /// <returns>true if they were saved</returns>
        internal bool SaveMany(List<TEntity> entities)
        {
            try {
                using (IBox box = Auto.Cube()) {
                    foreach (TEntity entity in entities) {
                        box[Table].Insert(entity);
                    }
                    CommitResult result = box.Commit();
                    if (result.Equals(CommitResult.OK)) {
                        return true;
                    }
                    Log.Info("[Dao] SaveMany: commit result: [" + result.GetErrorMsg(box) + "]");
                }
            } catch (Exception ex) {
                Log.Error("[Dao] SaveMany: Couldn't complete db operation, [" + ex.Message + "]");
            }

            return false;
        }

        /// <summary>
        /// Removes entities in one transaction, which is much faster than one by one.
        /// </summary>
        /// <param name="ids">IDs of the entities to remove</param>
        /// <returns>true if they were removed</returns>
        internal bool RemoveMany(List<long> ids)
        {
            try {
                using (IBox box = Auto.Cube()) {
                    foreach (long id in ids) {
                        box[Table, id].Delete();
                    }
                    CommitResult result = box.Commit();
                    if (result.Equals(CommitResult.OK)) {
                        return true;
                    }
                    Log.Info("[Dao] RemoveMany: commit result: [" + result.GetErrorMsg(box) + "]");
                }
            } catch (Exception ex) {
                Log.Error("[Dao] RemoveMany: Couldn't complete db operation, [" + ex.Message + "]");
            }

            return false;
        }

        /// <summary>
        /// Removes up to the given number of entities in one transaction, which is much faster than one by one.
        /// </summary>
        /// <param name="limit">the most entities to remove</param>
        /// <returns>number of removed entities</returns>
        internal int RemoveSome(int limit)
        {
            try {
                List<TEntity> list = Auto.Select<TEntity>("from " + Table + " limit 0," + limit);
                if (list.Count == 0) {
                    return 0;
                }

                using (IBox box = Auto.Cube()) {
                    foreach (TEntity entity in list) {
                        box[Table, entity.GetId()].Delete();
                    }
                    CommitResult result = box.Commit();
                    if (result.Equals(CommitResult.OK)) {
                        return list.Count;
                    }
                    Log.Info("[Dao] RemoveSome: commit result: [" + result.GetErrorMsg(box) + "]");
                }
            } catch (Exception ex) {
                Log.Error("[Dao] RemoveSome: Couldn't complete db operation, [" + ex.Message + "]");
            }

            return 0;
        }

        public long GenerateNewId()
        {
            long result;
            try {
                result = Auto.NewId();
                if (result < 0) {
                    Log.Info("[Dao] GenerateNewId: Auto.NewId result: [" + result + "]");
                }
                return result;
            } catch (Exception ex) {
                result = 0;
                Log.Error("[Dao] GenerateNewId: Couldn't complete db operation, [" + ex.Message + "]");
            }

            return result;
        }
    }
}
