namespace PhotoVault;

// Jobs are added, selected and removed on the UI thread. Workers only publish the latest detail.
sealed class WorkBoard
{
    readonly List<Job> jobs = [];
    internal IReadOnlyList<Job> Jobs => jobs;
    internal Job? Current { get; private set; }
    internal void Select(Job job) { if (jobs.Contains(job)) Current = job; }
    internal Job Start(string title)
    {
        var job = new Job(this, title);
        jobs.Add(job);
        Current ??= job;
        return job;
    }

    internal sealed class Job(WorkBoard board, string title) : IDisposable
    {
        volatile string detail = "";
        public void Report(string text) => detail = text;
        public string Caption => string.IsNullOrEmpty(detail) ? title : title + " · " + detail;
        public void Dispose()
        {
            board.jobs.Remove(this);
            if (board.Current == this) board.Current = board.jobs.FirstOrDefault();
        }
    }
}
