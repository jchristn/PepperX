/**
 * Answers a function that moves the focus to the element with this ID after the next render. Call it with the state
 * change that removes what had the focus (a deleted row, a closed dialog): the dialog gives the focus back to its opener
 * first, and this has the last word. The element needs a `tabIndex` (`Card` and `PageHeader` set one with `titleId`).
 */

import { useEffect, useReducer } from 'react';

export default function useFocusRequest(id) {
  const [requests, request] = useReducer((count) => count + 1, 0);
  useEffect(() => {
    if (requests > 0) document.getElementById(id)?.focus();
  }, [requests, id]);
  return request;
}
