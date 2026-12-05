using Microsoft.ML.OnnxRuntime;

namespace Fermata.Audio.Onnx;

internal static class OnnxInference
{
    public static IDisposableReadOnlyCollection<DisposableNamedOnnxValue> Run(
        InferenceSession session, IReadOnlyCollection<NamedOnnxValue> inputs, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var options = new RunOptions();
        using var registration = ct.Register(static state => ((RunOptions)state!).Terminate = true, options);
        try
        {
            return session.Run(inputs, session.OutputNames, options);
        }
        catch (OnnxRuntimeException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
    }
}
