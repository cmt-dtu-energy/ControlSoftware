using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace EFMExperimentsLibrary
{
    public class HallProbeInstrument : Instrument
    {
        private MHMHallprobe probe;

        public HallprobeSettings settings {set; get;}

        private bool keepData = true;

        public HallProbeInstrument( string file) : base()
        {
            probe = new MHMHallprobe(file);
            settings = new HallprobeSettings();
        }
        public override void initializeInstrument()
        {
            base.initializeInstrument();
            
        }
        
        protected override void initializeAsync()
        {
            base.initializeAsync();
        
        }

        /**
         * 
         * */
        protected override InstrumentDataset getInstrumentData()
        {
           
            return probe.updateReading(keepData);
            

        }

        /**
         *
         * */
        protected override void updateSettings()
        {
            base.updateSettings();
            if (settings.settingsChanged)
            {
                keepData = settings.storeData;

                settings.settingsChanged = false;
            }
        }


        /**
         * Stores the data that was just received from the PSU
         * */
        protected override void storeData(InstrumentDataset data)
        {
            base.storeData(data);
            try
            {
                InstrumentDatasetEventArgs datEvent = new InstrumentDatasetEventArgs();

                datEvent.dataSet = data;

                if (datEvent.dataSet != null)
                    OnSaveData(datEvent);
            }
            catch (Exception ex)
            {

            }
        }

        /**
         * Decides whether the saver-object should process the data
         * based on the settings (how often to save compared to how often data is retrieved from the device)
         * */
        protected override void updateEvents()
        {
            base.updateEvents();

        }

        protected override void updateErrors()
        {
            base.updateErrors();
            
        }

        /**
         * Returns the latest data set (for one set of measurements,
         * i.e. two values of the current and two values of the voltage)
         * */
        public override InstrumentDataset getLatestData()
        {
            return base.getLatestData();
            //Todo
        }
        
        /**
         * Called when the worker thread has finished with the instrument
         * */
        protected override void instrumentFinished()
        {
            base.instrumentFinished();
           
            OnInstrumentFinished(new EventArgs());
        }
    }

    public class HallprobeSettings : InstrumentSettings
    {
        //if set to false the data collected from the  MHM application is not passed on to further processing
        //this is used when the stage is moving and data should not be collected.
        public bool storeData { get; private set; }

        public HallprobeSettings() : base()
        {
            storeData = true;
        }
        public void setStoreData( bool v )
        {
            storeData = v;
            settingsChanged = true;
        }
    }
}
