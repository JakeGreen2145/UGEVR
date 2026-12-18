import numpy as np


def requested_pose(case):
    """Independent OpenVR expectations for Test-SimulatedTracking.ps1."""
    pose = np.eye(3, 4)
    pose[1, 3] = 1.7
    if case in ('x', 'y', 'z'):
        pose['xyz'.index(case), 3] += .2 if case == 'y' else .25
    elif case != 'reset':
        i, j, degrees = {'yaw': (2, 0, 30), 'pitch': (1, 2, 20), 'roll': (0, 1, 15)}[case]
        angle = np.deg2rad(degrees)
        pose[i, i] = pose[j, j] = np.cos(angle)
        pose[i, j], pose[j, i] = -np.sin(angle), np.sin(angle)
    return pose
