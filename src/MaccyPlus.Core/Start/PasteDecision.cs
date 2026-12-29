namespace MaccyPlus.Core;

public enum PasteStep { Refuse, Wait, Send, ReleaseAndSend }

public static class PasteDecision
{
    public static PasteStep Focus(bool exists, bool foreground, bool canInject, bool timeLeft)
    {
        if (!exists || !canInject) return PasteStep.Refuse;
        if (foreground) return PasteStep.Send;
        return timeLeft ? PasteStep.Wait : PasteStep.Refuse;
    }

    public static PasteStep Input(bool safeTarget, bool ownSequence, bool modifiersHeld, bool timeLeft)
    {
        if (!safeTarget || !ownSequence) return PasteStep.Refuse;
        if (!modifiersHeld) return PasteStep.Send;
        return timeLeft ? PasteStep.Wait : PasteStep.ReleaseAndSend;
    }
}
