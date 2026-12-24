using GlpiPilot.Runtime;

// The rule of admission on its own: who runs beside whom, who passes whom, and that nobody waits for ever.
internal static class OperationLaneChecks
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Lanes: without a question everything keeps the order of arrival", async () =>
        {
            var lanes = new OperationLanes(); var order = new List<int>();
            await lanes.EnterAsync(OperationLane.Exclusive, false, default);
            var all = Enumerable.Range(0, 12).Select(async index =>
            {
                var lane = index % 3 == 0 ? OperationLane.Exclusive : OperationLane.Beside;
                await lanes.EnterAsync(lane, false, default); lock (order) order.Add(index); await Task.Yield(); lanes.Leave(lane);
            }).ToArray();
            Require(all.All(task => !task.IsCompleted), "Rien ne passe pendant une opération exclusive.");
            lanes.Leave(OperationLane.Exclusive);
            await Task.WhenAll(all).WaitAsync(Limit);
            Require(order.SequenceEqual(Enumerable.Range(0, 12)), string.Join(" ", order));
        }),
        ("Lanes: during a question the short operations pass, the exclusive ones and a second question wait", async () =>
        {
            var lanes = new OperationLanes();
            await lanes.EnterAsync(OperationLane.Question, false, default);
            var exclusive = lanes.EnterAsync(OperationLane.Exclusive, false, default); var second = lanes.EnterAsync(OperationLane.Question, false, default);
            var first = lanes.EnterAsync(OperationLane.Beside, false, default); var next = lanes.EnterAsync(OperationLane.Beside, false, default);
            Require(first.IsCompletedSuccessfully && !next.IsCompleted && !exclusive.IsCompleted && !second.IsCompleted, "Une seule opération courte à la fois, à côté de la question.");
            lanes.Leave(OperationLane.Beside); await next.WaitAsync(Limit);
            lanes.Leave(OperationLane.Question);
            Require(!exclusive.IsCompleted, "L’opération exclusive attend aussi l’opération courte.");
            lanes.Leave(OperationLane.Beside); await exclusive.WaitAsync(Limit);
            Require(!second.IsCompleted, "La seconde question suit l’opération arrivée avant elle.");
            lanes.Leave(OperationLane.Exclusive); await second.WaitAsync(Limit);
        }),
        ("Lanes: nothing passes an operation that leaves the session, and the stopped question can still finish", async () =>
        {
            var lanes = new OperationLanes(); using var stopped = new CancellationTokenSource();
            await lanes.EnterAsync(OperationLane.Question, false, default); await lanes.EnterAsync(OperationLane.Beside, false, default);
            var change = lanes.EnterAsync(OperationLane.Exclusive, true, default); var read = lanes.EnterAsync(OperationLane.Beside, false, default);
            var turn = lanes.JoinAsync(default); var abandoned = lanes.JoinAsync(stopped.Token); stopped.Cancel();
            try { await abandoned.WaitAsync(Limit); throw new InvalidOperationException("Une question arrêtée a pris son tour."); } catch (OperationCanceledException) { }
            lanes.Leave(OperationLane.Beside);
            using (await turn.WaitAsync(Limit)) Require(!change.IsCompleted && !read.IsCompleted, "La question passe devant ce qui attend sa fin.");
            Require(!read.IsCompleted, "Une lecture a doublé le changement de session.");
            lanes.Leave(OperationLane.Question); await change.WaitAsync(Limit);
            Require(await lanes.JoinAsync(default) is null, "Une opération exclusive a déjà son tour.");
            lanes.Leave(OperationLane.Exclusive); await read.WaitAsync(Limit);
        }),
        ("Lanes: thousands of operations, some abandoned, never overlap wrongly and never wait for ever", async () =>
        {
            var lanes = new OperationLanes(); var random = new Random(20261222); var gate = new object();
            int shorts = 0, questions = 0, exclusives = 0, done = 0; string? wrong = null;
            void Check() { if (shorts + exclusives > 1 || questions > 1 || exclusives > 0 && questions > 0) wrong ??= $"{shorts} courtes, {questions} questions, {exclusives} exclusives"; }
            var all = Enumerable.Range(0, 4000).Select(_ => (Lane: (OperationLane)random.Next(3), Barrier: random.Next(20) == 0, Abandon: random.Next(6) == 0 ? random.Next(1, 40) : 0, Yields: random.Next(4)))
                .Select(plan => Task.Run(async () =>
                {
                    using var ct = plan.Abandon > 0 ? new CancellationTokenSource(plan.Abandon) : new CancellationTokenSource();
                    try { await lanes.EnterAsync(plan.Lane, plan.Barrier, ct.Token); } catch (OperationCanceledException) { return; }
                    lock (gate) { if (plan.Lane == OperationLane.Beside) shorts++; else if (plan.Lane == OperationLane.Question) questions++; else exclusives++; Check(); }
                    for (var turn = 0; turn < plan.Yields; turn++) await Task.Yield();
                    if (plan.Lane == OperationLane.Question) using (await lanes.JoinAsync(default)) lock (gate) { shorts++; Check(); shorts--; }
                    lock (gate) { if (plan.Lane == OperationLane.Beside) shorts--; else if (plan.Lane == OperationLane.Question) questions--; else exclusives--; done++; }
                    lanes.Leave(plan.Lane);
                })).ToArray();
            await Task.WhenAll(all).WaitAsync(Limit);
            Require(wrong is null && done > 2000, wrong ?? "Trop peu d’opérations : " + done);
            foreach (var lane in Enum.GetValues<OperationLane>()) { await lanes.EnterAsync(lane, false, default).WaitAsync(Limit); lanes.Leave(lane); }
        })
    ];

    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
