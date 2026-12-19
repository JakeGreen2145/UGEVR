using UnityEngine;

namespace UGEVR.Examples
{
    // Deliberately permit two instances to exercise ambiguous selection.
    public sealed class ProbeDial : MonoBehaviour
    {
        public int Level { get; set; }
        public int Captured { get; private set; }
        public int Calls { get; private set; }

        public void Capture()
        {
            Captured = Level;
            ++Calls;
        }
    }
}
