using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.IO;

namespace EFMExperimentsLibrary
{
    /**
     * Reads the field data that the MHM application appends to a csv file.
     *
     * The MHM application writes ~1000 lines per second to the newest csv file in its folder.
     * Each poll only reads the bytes that were appended since the previous poll, so the cost of a
     * poll does not grow with the size of the file. (The previous version copied and re-read the
     * whole file on every poll, which made the scanner slower and slower during a measurement.)
     */
    public class MHMHallprobe
    {
        //upper limit on how much is read in one poll; a larger backlog is read over the following polls
        private const int maxBytesPerRead = 16 * 1024 * 1024;

        private string filePath = "";
        private string currentFilename = "";
        private string[] header = null;

        //byte position in the current file up to which complete lines have been read
        private long readPosition = 0;
        //true once the "DATA" line has been seen and the next line (the column header) is expected
        private bool waitingForHeader = false;
        private bool headerFound = false;

        //time of the first stored data point in the current file; the time column is relative to it
        private DateTime startTime;
        private bool startTimeSet = false;

        private byte[] buffer = new byte[64 * 1024];

        private struct DataLine
        {
            public double Bx, By, Bz, T;
            public int h, m, s, msec;
        }

        /**
        Initializes the loader with a given data folder.
        Data already in the newest file is skipped: only data written after this point is returned by updateReading.
        */
        public MHMHallprobe(string file)
        {
            filePath = file;
            skipExistingData();
        }

        /**
         * Reads the lines appended to the newest data file since the last call.
         * Returns null if there are no new data points (or saveData is false, in which case new lines are discarded).
         * */
        public MHMDataSet updateReading(bool saveData)
        {
            try
            {
                if (!selectNewestFile())
                    return null;

                List<DataLine> points = new List<DataLine>();
                foreach (string line in readNewLines())
                {
                    DataLine point;
                    if (processLine(line, out point) && saveData)
                    {
                        if (!startTimeSet)
                        {
                            startTime = MHMDataSet.makeTimestamp(point.h, point.m, point.s, point.msec);
                            startTimeSet = true;
                        }
                        points.Add(point);
                    }
                }

                if (points.Count == 0)
                    return null;

                MHMDataSet data = new MHMDataSet(points.Count, startTime);
                foreach (DataLine p in points)
                {
                    data.addDataPoint(p.Bx, p.By, p.Bz, p.h, p.m, p.s, p.msec, p.T);
                }
                return data;
            }
            catch (IOException)
            {
                //the file or folder is temporarily unavailable (e.g. locked or being replaced): try again at the next poll
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        /**
         * Positions the reader at the end of the newest file, after finding its header and first time stamp
         * (so the time column is relative to the start of the file, as before).
         * */
        private void skipExistingData()
        {
            try
            {
                if (!selectNewestFile())
                    return;

                //read from the top until the header and the first data line have been found
                while (!startTimeSet)
                {
                    List<string> lines = readNewLines();
                    if (lines.Count == 0)
                        break;
                    foreach (string line in lines)
                    {
                        DataLine point;
                        if (processLine(line, out point) && !startTimeSet)
                        {
                            startTime = MHMDataSet.makeTimestamp(point.h, point.m, point.s, point.msec);
                            startTimeSet = true;
                        }
                    }
                }

                //jump to the end of the last complete line, without reading the rest of the file
                using (FileStream fs = openCurrentFile())
                {
                    long length = fs.Length;
                    if (length > readPosition)
                    {
                        int tail = (int)Math.Min(length - readPosition, buffer.Length);
                        fs.Seek(length - tail, SeekOrigin.Begin);
                        int n = readFully(fs, buffer, tail);
                        int lastNewline = n > 0 ? Array.LastIndexOf(buffer, (byte)'\n', n - 1) : -1;
                        if (lastNewline >= 0)
                            readPosition = Math.Max(readPosition, length - tail + lastNewline + 1);
                    }
                }
            }
            catch (IOException)
            {
                //nothing to skip; reading starts normally at the next poll
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        /**
         * Finds the newest csv file in the folder. Starts again from the top of the file if it is a new file.
         * Returns false if there is no file to read.
         * */
        private bool selectNewestFile()
        {
            string[] files = Directory.GetFiles(filePath, "*.csv");
            if (files.Length == 0)
                return false;

            DateTime[] fileWrites = new DateTime[files.Length];
            for (int i = 0; i < fileWrites.Length; i++)
            {
                fileWrites[i] = File.GetLastWriteTime(files[i]);
            }
            Array.Sort(fileWrites, files);

            //check if the file is new or whether we are already loading from it (the youngest file is the last one)
            if (!currentFilename.Equals(files[files.Length - 1]))
            {
                currentFilename = files[files.Length - 1];
                resetFileState();
            }
            return true;
        }

        private void resetFileState()
        {
            readPosition = 0;
            waitingForHeader = false;
            headerFound = false;
            header = null;
            startTimeSet = false;
        }

        private FileStream openCurrentFile()
        {
            //the MHM application has the file open for writing while we read it
            return new FileStream(currentFilename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        /**
         * Returns the complete lines appended since the last read. An unfinished last line is left for the next read.
         * */
        private List<string> readNewLines()
        {
            List<string> lines = new List<string>();
            int n;
            using (FileStream fs = openCurrentFile())
            {
                long length = fs.Length;
                if (length < readPosition)
                {
                    //the file has been truncated or rewritten: start again from the top
                    resetFileState();
                }
                long available = length - readPosition;
                if (available <= 0)
                    return lines;

                int toRead = (int)Math.Min(available, maxBytesPerRead);
                if (buffer.Length < toRead)
                    buffer = new byte[Math.Min(maxBytesPerRead, Math.Max(toRead, 2 * buffer.Length))];

                fs.Seek(readPosition, SeekOrigin.Begin);
                n = readFully(fs, buffer, toRead);
            }
            if (n <= 0)
                return lines;

            int lastNewline = Array.LastIndexOf(buffer, (byte)'\n', n - 1);
            if (lastNewline < 0)
                return lines; //no complete line yet

            int start = 0;
            if (readPosition == 0 && n >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF)
                start = 3; //skip the UTF-8 byte order mark

            string text = Encoding.UTF8.GetString(buffer, start, lastNewline + 1 - start);
            readPosition += lastNewline + 1;

            string[] parts = text.Split('\n');
            //the text ends with '\n', so the last part is empty
            for (int i = 0; i < parts.Length - 1; i++)
            {
                lines.Add(parts[i].TrimEnd('\r'));
            }
            return lines;
        }

        private static int readFully(FileStream fs, byte[] buf, int count)
        {
            int total = 0;
            while (total < count)
            {
                int r = fs.Read(buf, total, count - total);
                if (r <= 0)
                    break;
                total += r;
            }
            return total;
        }

        /**
         * Handles one line of the file. Returns true if it is a valid data line (parsed into point).
         * Lines up to and including the column header, and lines that cannot be parsed, return false.
         * */
        private bool processLine(string line, out DataLine point)
        {
            point = new DataLine();
            if (!headerFound)
            {
                if (waitingForHeader)
                {
                    header = line.Split(';');
                    headerFound = true;
                    waitingForHeader = false;
                }
                else if (String.Equals("DATA", line))
                {
                    waitingForHeader = true;
                }
                return false;
            }

            string[] pieces = line.Split(';');
            try
            {
                point.Bx = Convert.ToDouble(pieces[4]);
                point.By = Convert.ToDouble(pieces[5]);
                point.Bz = Convert.ToDouble(pieces[6]);
                point.h = Convert.ToInt32(pieces[0]);
                point.m = Convert.ToInt32(pieces[1]);
                point.s = Convert.ToInt32(pieces[2]);
                point.msec = Convert.ToInt32(pieces[3]);
                point.T = Convert.ToDouble(pieces[7]);
                //make sure the time stamp is valid before accepting the line
                MHMDataSet.makeTimestamp(point.h, point.m, point.s, point.msec);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
    public enum HallprobeDataArrayIndices { Bx, By, Bz, Bnorm, temperature, time }
    public class MHMDataSet : InstrumentDataset
    {
        public double[] Bx { get; private set; }
        public double[] By { get; private set; }
        public double[] Bz { get; private set; }
        public double[] Bnorm { get; private set; }
        public double[] T { get; private set; }
        public DateTime[] timestamp { get; private set; }

        //current index of the data set
        private int index = 0;

        private DateTime startTime;
        private bool startTimeSet = false;

        public MHMDataSet(int size)
        {
            initData(size);
        }
        public MHMDataSet( int size, DateTime st )
        {
            initData(size);
            startTime = st;
            startTimeSet = true;
        }

        public void initData( int size )
        {
            Bx = new double[size];
            By = new double[size];
            Bz = new double[size];
            Bnorm = new double[size];
            T = new double[size];
            timestamp = new DateTime[size];
            index = 0;

        }

        /**
         * Time stamp of a data line: the MHM file only has the time of day, so today's date is used.
         * */
        public static DateTime makeTimestamp(int h, int m, int s, int msec)
        {
            DateTime now = DateTime.Now;
            return new DateTime(now.Year, now.Month, now.Day, h, m, s, msec);
        }

        /**
            * Throws an exception if the buffer is full.
            * */
        public void addDataPoint(double Bx_, double By_, double Bz_, int h, int m, int s, int msec, double T_)
        {
            if (index >= Bx.Length)
            {
                throw new Exception();
            }
            else
            {
                //calculate the field norm
                double Bnorm_ = Math.Sqrt(Bx_ * Bx_ + By_ * By_ + Bz_ * Bz_);

                Bx[index] = Bx_;
                By[index] = By_;
                Bz[index] = Bz_;
                Bnorm[index] = Bnorm_;
                T[index] = T_;
                timestamp[index] = makeTimestamp(h, m, s, msec);
                if (!startTimeSet)
                {
                    startTime = timestamp[index];
                    startTimeSet = true;
                }
                index++;
            }

        }

        public override double[,] getLatestData()
        {
            double[,] dat = new double[6,Bx.Length] ;

            for (int i = 0; i < Bx.Length; i++)
            {
                dat[(int)HallprobeDataArrayIndices.Bx, i] = Bx[i];
                dat[(int)HallprobeDataArrayIndices.By, i] = By[i];
                dat[(int)HallprobeDataArrayIndices.Bz, i] = Bz[i];
                dat[(int)HallprobeDataArrayIndices.Bnorm, i] = Bnorm[i];
                dat[(int)HallprobeDataArrayIndices.temperature, i] = T[i];
                dat[(int)HallprobeDataArrayIndices.time, i] = (timestamp[i] - startTime).Ticks / TimeSpan.TicksPerSecond;
            }
            return dat;
        }

    }
}
