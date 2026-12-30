using System.Collections.Generic;
using UnityEngine;


namespace SigmaCartographerPlugin
{
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    class Cartographer : MonoBehaviour
    {
        void Start()
        {
            // On the runner, because this object is gone as soon as the scene changes
            JobRunner.Instance.StartCoroutine(DebugMenu.Register());

            if (!UserSettings.AutoRun) return;

            List<Job> jobs = Job.FromSettings(UserSettings.Loaded);
            Debug.LOG("Cartographer", "autoRun is on, starting " + jobs.Count + " jobs.");

            foreach (Job job in jobs)
                JobRunner.Instance.Add(job);
        }
    }
}
