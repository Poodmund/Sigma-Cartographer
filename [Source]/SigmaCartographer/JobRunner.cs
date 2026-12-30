using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;


namespace SigmaCartographerPlugin
{
    internal abstract class Job
    {
        internal string title;

        /// <summary> From 0 to 1. </summary>
        internal double progress = 0;

        /// <summary> Where the output goes, once it is known. </summary>
        internal string folder = null;

        /// <summary> Something the user should know about the result. </summary>
        internal string warning = null;

        /// <summary> Does the work in small steps. Yield null once runner.OutOfTime is true. </summary>
        internal abstract IEnumerator Run(JobRunner runner);

        /// <summary> Always called at the end, even if the job failed or was cancelled. </summary>
        internal virtual void CleanUp() { }

        internal abstract ConfigNode ToNode();

        internal static Job FromNode(ConfigNode node)
        {
            switch (node.name)
            {
                case "Maps": return MapGenerator.Create(MapSettings.FromNode(node));
                case "Render": return new PlanetRenderer(RenderSettings.FromNode(node));
                case "Info": return new BodyInfo(node);
                default: return null;
            }
        }

        /// <summary> All jobs in the settings, in the order they have always been run. </summary>
        internal static List<Job> FromSettings(ConfigNode settings)
        {
            List<Job> jobs = new List<Job>();

            foreach (string name in UserSettings.jobNodes)
            {
                foreach (ConfigNode node in settings?.GetNodes(name) ?? new ConfigNode[0])
                    jobs.Add(FromNode(node));
            }

            return jobs;
        }
    }

    /// <summary> Runs one job after the other, using only a part of each frame so that the game never freezes. </summary>
    internal class JobRunner : MonoBehaviour
    {
        static JobRunner _instance;
        internal static JobRunner Instance
        {
            get
            {
                if (_instance == null)
                {
                    GameObject host = new GameObject("SigmaCartographer");
                    DontDestroyOnLoad(host);
                    _instance = host.AddComponent<JobRunner>();
                }

                return _instance;
            }
        }

        readonly List<Job> waiting = new List<Job>();
        readonly Stack<IEnumerator> steps = new Stack<IEnumerator>();
        readonly Stopwatch frame = new Stopwatch();
        readonly Stopwatch total = new Stopwatch();
        bool ranInBackground;

        internal Job Current { get; private set; }
        internal int Waiting { get { return waiting.Count; } }
        internal bool Busy { get { return Current != null || waiting.Count > 0; } }
        internal string Message { get; private set; } = "Ready.";
        internal string LastFolder { get; private set; }
        internal TimeSpan Elapsed { get { return total.Elapsed; } }

        internal bool OutOfTime
        {
            get { return frame.ElapsedMilliseconds >= UserSettings.FrameTime; }
        }

        internal TimeSpan? Remaining
        {
            get
            {
                if (Current == null || Current.progress < 0.005 || total.Elapsed.TotalSeconds < 1) return null;
                return TimeSpan.FromSeconds(total.Elapsed.TotalSeconds * (1 - Current.progress) / Current.progress);
            }
        }

        internal void Add(Job job)
        {
            if (!Busy)
            {
                ranInBackground = Application.runInBackground;
                Application.runInBackground = true;
            }

            waiting.Add(job);
        }

        internal void Cancel()
        {
            if (Current != null) End("Cancelled: " + Current.title);
        }

        internal void CancelAll()
        {
            waiting.Clear();
            Cancel();
        }

        void Update()
        {
            frame.Reset();
            frame.Start();

            if (Current == null)
            {
                if (waiting.Count == 0) return;

                Current = waiting[0];
                waiting.RemoveAt(0);
                Debug.LOG("JobRunner", "Started: " + Current.title);
                total.Reset();
                total.Start();
                steps.Push(Current.Run(this));
            }

            try
            {
                while (steps.Count > 0)
                {
                    IEnumerator step = steps.Peek();

                    if (!step.MoveNext())
                        steps.Pop();
                    else if (step.Current is IEnumerator inner)
                        steps.Push(inner);
                    else
                        return;
                }

                LastFolder = Current.folder ?? LastFolder;
                End("Finished: " + Current.title + " (" + Format(total.Elapsed) + ")" + (Current.warning != null ? ". " + Current.warning : ""));
            }
            catch (Exception e)
            {
                Debug.LOG("JobRunner", "ERROR - " + e);
                End("Failed: " + Current.title + " - " + e.Message);
            }
        }

        void End(string message)
        {
            Job job = Current;
            Current = null;
            steps.Clear();
            Message = message;
            Debug.LOG("JobRunner", message);

            try { job.CleanUp(); }
            catch (Exception e) { Debug.LOG("JobRunner", "ERROR - Failed to clean up. " + e); }

            if (!Busy) Application.runInBackground = ranInBackground;
        }

        void OnDestroy()
        {
            CancelAll();
        }

        internal static string Format(TimeSpan time)
        {
            if (time.TotalHours >= 1) return (int)time.TotalHours + " h " + time.Minutes + " min";
            if (time.TotalMinutes >= 1) return time.Minutes + " min " + time.Seconds + " s";
            return time.TotalSeconds.ToString("F1") + " s";
        }
    }
}
