using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Threading;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// Runs queued work on Unity's main thread. Game objects may only be touched from there, so every
/// request handler is queued here by the HTTP thread and run in <see cref="Update"/>.
/// </summary>
public sealed class MainThread : MonoBehaviour
{
    private readonly ConcurrentQueue<Action> m_Queue = new();

    private static int s_Frame;

    /// <summary>Last frame the main thread pumped the queue. Readable from any thread: tells a client whether the game is frozen.</summary>
    public static int Frame => Volatile.Read(ref s_Frame);

    public void Enqueue(Action action) => m_Queue.Enqueue(action);

    public void Run(IEnumerator coroutine) => StartCoroutine(coroutine);

    /// <summary>
    /// Work a game's branch runs at the start of every frame, before the queue (a scene watcher, events); each handler's
    /// exception is logged and the others still run.
    /// </summary>
    public static event Action EachFrame;

    private void Update()
    {
        Volatile.Write(ref s_Frame, Time.frameCount);

        Action eachFrame = EachFrame;
        if (eachFrame != null)
        {
            foreach (Action handler in eachFrame.GetInvocationList())
            {
                try
                {
                    handler();
                }
                catch (Exception e)
                {
                    ControlPlugin.Log.LogError(e);
                }
            }
        }

        // Bounded so a burst of requests cannot stall a frame forever
        for (int i = 0; i < 64 && m_Queue.TryDequeue(out Action action); i++)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                ControlPlugin.Log.LogError(e);
            }
        }
    }
}
