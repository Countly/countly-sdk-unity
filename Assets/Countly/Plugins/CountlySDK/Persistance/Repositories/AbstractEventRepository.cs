using Plugins.CountlySDK.Helpers;
using Plugins.CountlySDK.Models;
using Plugins.CountlySDK.Persistance.Dao;
using Plugins.CountlySDK.Persistance.Entities;
using Plugins.iBoxDB;
using UnityEngine;

namespace Plugins.CountlySDK.Persistance.Repositories
{
    public abstract class AbstractEventRepository : Repository<EventEntity, CountlyEventModel>
    {
        private const int LeftoverRowsPerStart = 10000;
        private readonly SegmentDao _segmentDao;
        protected readonly CountlyLogHelper Log;

        protected AbstractEventRepository(Dao<EventEntity> dao, SegmentDao segmentDao, CountlyLogHelper log) : base(dao, log)
        {
            Log = log;
            _segmentDao = segmentDao;

        }

        /// <summary>
        /// Loads the stored events. Each one holds its segmentation. Versions up to 24.8.2 stored the segmentation a
        /// second time in rows of its own and never removed them, so what is left of these is removed here, in portions
        /// that do not hold up the start of the app.
        /// </summary>
        public override void Initialize()
        {
            base.Initialize();

            int removed = _segmentDao.RemoveSome(LeftoverRowsPerStart);
            if (removed > 0) {
                Log.Debug("[" + GetType().Name + "] Initialize, removed leftover segmentation rows: [" + removed + "]");
            }
        }

        protected override CountlyEventModel ConvertEntityToModel(EventEntity entity)
        {
            return Converter.ConvertEventEntityToEventModel(entity, Log);
        }

        protected override EventEntity ConvertModelToEntity(CountlyEventModel model)
        {
            return Converter.ConvertEventModelToEventEntity(model, GenerateNewId());
        }

        public override bool Enqueue(CountlyEventModel model)
        {
            Log.Debug("[" + GetType().Name + "] Enqueue: \n" + model);

            bool res = base.Enqueue(model);
            if (!res) {
                return false;
            }

            Log.Debug("[" + GetType().Name + "] Event repo enqueue: \n" + model + ", segment: " + model.Segmentation);

            return true;
        }

        public override CountlyEventModel Dequeue()
        {
            CountlyEventModel @event = base.Dequeue();

            Log.Debug("[" + GetType().Name + "] Event repo Dequeue: \n" + @event.ToString() + ", segment: " + @event.Segmentation?.ToString());
            return @event;
        }

        public override void Clear()
        {
            base.Clear();
            _segmentDao?.RemoveAll();
        }
    }
}
