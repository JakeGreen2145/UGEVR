import hashlib
import unittest

from diagnostics.UnityLocalInput.verify_vector import verify_vector


def fixture():
    lines=["LOCAL_INPUT paired user=11 device=21 peerUser=12 peerDevice=22 scheme=OwnedGamepad"]
    packets={5:[(11,21,"Interact",1)],7:[(11,21,"Release",0),(12,22,"Move",1)],
             10:[(11,21,"Move",.5)],11:[(11,21,"Move",0)],12:[(11,21,"Interact",1)]}
    for i in range(1,14):
        phase="Admitted" if i==1 else "Cancelled" if i==13 else "Sample"
        lines.append(f"LOCAL_VECTOR route frame={min(i,12)} phase={phase} x={.5 if i==10 else 0} "
                     f"west=False confirm={i in (5,6,12)} shifted={2<=i<=9 or i==12}")
        batch=packets.get(i,[])
        for kind in ("callback","receipt"):
            for user,device,action,x in batch:
                lines.append(f"LOCAL_INPUT {kind} user={user} device={device} phase={i+3} "
                             f"frame={20+i} update=Dynamic updateCount={60+i} action={action} x={x} y=0")
    lines += ["LOCAL_INPUT revoked owned_device_and_layout_removed;current=not_required;"
              "addFailures=0;removeFailures=0;layoutRegisters=1;layoutRemoves=1","LOCAL_VECTOR passed"]
    return "\n".join(lines).encode()


class VectorReplay(unittest.TestCase):
    def test_exact_vector(self):
        data=fixture()
        self.assertEqual(verify_vector(data,hashlib.sha256(data).hexdigest(),0)["localCallbacks"],5)

    def test_changed_vectors_and_custody_refuse(self):
        for before,after in [
            (b"frame=8 phase=Sample x=0",b"frame=8 phase=Sample x=1"),
            (b"phase=Cancelled x=0",b"phase=Sample x=0"),
            (b"user=12 device=22 phase=10",b"user=11 device=21 phase=10"),
            (b"LOCAL_VECTOR passed",b"LOCAL_VECTOR passed\nLOCAL_INPUT late"),
            (b"updateCount=67 action=Release",b"updateCount=66 action=Release"),
        ]:
            with self.subTest(before=before):
                data=fixture().replace(before,after)
                self.assertNotEqual(data,fixture())
                with self.assertRaises(ValueError):
                    verify_vector(data,hashlib.sha256(data).hexdigest(),0)
