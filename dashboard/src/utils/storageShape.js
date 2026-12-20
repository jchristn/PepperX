/**
 * Which shape a deployment has, decided in one place and never from row counts: Memory is the server's mode, a single
 * node is one whose storage node runs inside the controller, and everything else is scale-out, including one separate
 * storage node with one controller.
 */
export function storageShape(mode, storageNodes = []) {
  if (mode === 'Memory') return 'Memory';
  return storageNodes.some((node) => node.IsInProcess) ? 'SingleNode' : 'ScaleOut';
}
