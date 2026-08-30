using System;
using System.Collections;

namespace BIG.Unity
{
    /// <summary>
    /// This executor is created automatically by <see cref="GameInitializer"/>.
    /// It handles all actions and coroutines that are queued in <see cref="MainThreadActionsQueue"/>.
    /// </summary>
    public class MainThreadActionsExecutor : BaseBehaviour
    {
        [Inject] private MainThreadActionsQueue _mainThreadActionsQueue;

        private void Update()
        {
            // Catch per item — one broken action must not abort the rest of the queue this frame.
            while (_mainThreadActionsQueue.Dequeue(out Action action))
            {
                try
                {
                    action?.Invoke();
                }
                catch (Exception e)
                {
                    Log($"Queued action exception: {e}", LogLevel.Error);
                }
            }

            while (_mainThreadActionsQueue.Dequeue(out IEnumerator coroutine))
            {
                try
                {
                    if (coroutine != null)
                        StartCoroutine(coroutine);
                }
                catch (Exception e)
                {
                    Log($"Queued coroutine exception: {e}", LogLevel.Error);
                }
            }
        }
    }
}
