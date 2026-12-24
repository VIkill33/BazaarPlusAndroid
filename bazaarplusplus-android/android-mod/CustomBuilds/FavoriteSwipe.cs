namespace BazaarPlusPlus.Android;

// Unity screen coordinates increase upwards. Reject other drag directions once
// the finger has left the initial jitter allowance, even if it later turns up.
internal sealed class FavoriteSwipe(int finger, float x, float y, float cardHeight)
{
    private readonly float _threshold = cardHeight / 3;
    internal bool Finished { get; private set; }

    internal bool Move(int id, float currentX, float currentY)
    {
        if (Finished) return false;
        var dx = Math.Abs(currentX - x);
        var dy = currentY - y;
        if (finger != id || _threshold <= 0 || dy < -_threshold / 4
            || (dx > _threshold / 3 && dx > dy))
        {
            Finished = true;
            return false;
        }
        if (dy < _threshold) return false;
        Finished = true;
        return true;
    }
}
