/**
 * Multi-delete on tables: the checkbox column, the bar, the confirmation, partial failures, and the limited
 * concurrency of row-by-row deletes (`DataTable` with `bulkDelete`, `utils/bulk.js`).
 */

import React, { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import '@testing-library/jest-dom/vitest';

import '../../i18n/index.js';
import DataTable from '../DataTable.jsx';
import TableFrame from '../TableFrame.jsx';
import { runBulk } from '../../utils/bulk.js';

const columns = [{ key: 'name', label: 'Name' }];
const rows = [
  { id: 'a', name: 'alpha' },
  { id: 'b', name: 'beta' },
  { id: 'c', name: 'gamma', locked: true },
];

function bulkFor(overrides = {}) {
  return {
    deleteOne: vi.fn(async () => {}),
    rowLabel: (item) => item.name,
    disabledReason: (item) => (item.locked ? 'Protected' : null),
    ...overrides,
  };
}

/** A table whose rows disappear once deleted, as a reload would do. */
function Harness({ bulk, initial = rows }) {
  const [items, setItems] = useState(initial);
  return (
    <DataTable
      columns={columns}
      items={items}
      bulkDelete={{
        ...bulk,
        onDone: async ({ succeeded }) => {
          await bulk.onDone?.({ succeeded });
          setItems((previous) => previous.filter((item) => !succeeded.includes(item)));
        },
      }}
    />
  );
}

describe('DataTable multi-delete', () => {
  it('labels every checkbox by row, and disables protected rows with the reason', () => {
    render(<DataTable columns={columns} items={rows} bulkDelete={bulkFor()} />);

    expect(screen.getByRole('checkbox', { name: 'Select every row on this page' })).toBeEnabled();
    expect(screen.getByRole('checkbox', { name: 'Select alpha' })).toBeEnabled();
    const locked = screen.getByRole('checkbox', { name: 'gamma cannot be selected: Protected' });
    expect(locked).toBeDisabled();
    expect(locked).toHaveAttribute('title', 'Protected');
  });

  it('selects only selectable rows with the header, and shows an indeterminate header for a partial selection', () => {
    render(<DataTable columns={columns} items={rows} bulkDelete={bulkFor()} />);
    const header = screen.getByRole('checkbox', { name: 'Select every row on this page' });

    fireEvent.click(screen.getByRole('checkbox', { name: 'Select alpha' }));
    expect(header.indeterminate).toBe(true);
    expect(screen.getByText('1 selected')).toBeInTheDocument();

    fireEvent.click(header);
    expect(header.indeterminate).toBe(false);
    expect(header).toBeChecked();
    expect(screen.getByText('2 selected')).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: 'gamma cannot be selected: Protected' })).not.toBeChecked();

    fireEvent.click(screen.getByRole('button', { name: 'Clear selection' }));
    expect(screen.queryByRole('region', { name: 'Actions on the selected rows' })).not.toBeInTheDocument();
  });

  it('confirms with the count, deletes each row, and reloads', async () => {
    const bulk = bulkFor({ onDone: vi.fn() });
    render(<Harness bulk={bulk} />);

    fireEvent.click(screen.getByRole('checkbox', { name: 'Select every row on this page' }));
    fireEvent.click(screen.getByRole('button', { name: 'Delete selected' }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText('Delete the selected records (2)? This cannot be undone.')).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete selected' }));

    await waitFor(() => expect(bulk.onDone).toHaveBeenCalled());
    expect(bulk.deleteOne).toHaveBeenCalledTimes(2);
    await waitFor(() => expect(screen.queryByText('alpha')).not.toBeInTheDocument());
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Actions on the selected rows' })).not.toBeInTheDocument();
  });

  it('reports partial failures by row and keeps the failed rows selected', async () => {
    const bulk = bulkFor({
      deleteOne: vi.fn(async (item) => {
        if (item.id === 'b') throw Object.assign(new Error('Conflict: still in use'), { status: 409 });
      }),
    });
    render(<Harness bulk={bulk} />);

    fireEvent.click(screen.getByRole('checkbox', { name: 'Select every row on this page' }));
    fireEvent.click(screen.getByRole('button', { name: 'Delete selected' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Delete selected' }));

    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText('Deleted 1 of 2. These could not be deleted and stay selected:')).toBeInTheDocument();
    expect(within(alert).getByText('beta')).toBeInTheDocument();
    expect(within(alert).getByText('Conflict: still in use')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('checkbox', { name: 'Select alpha' })).not.toBeInTheDocument());
    expect(screen.getByRole('checkbox', { name: 'Select beta' })).toBeChecked();
    expect(screen.getByText('1 selected')).toBeInTheDocument();
  });

  it('uses a bulk route when one is given', async () => {
    const deleteMany = vi.fn(async (items) => ({ failed: [{ item: items[1], error: new Error('Refused') }] }));
    const bulk = bulkFor({ deleteMany });
    render(<Harness bulk={bulk} />);

    fireEvent.click(screen.getByRole('checkbox', { name: 'Select every row on this page' }));
    fireEvent.click(screen.getByRole('button', { name: 'Delete selected' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Delete selected' }));

    expect(await screen.findByText('Refused')).toBeInTheDocument();
    expect(deleteMany).toHaveBeenCalledTimes(1);
    expect(bulk.deleteOne).not.toHaveBeenCalled();
  });

  it('asks for the count to be typed when requireCount says so', () => {
    render(<DataTable columns={columns} items={rows} bulkDelete={bulkFor({ requireCount: () => true })} />);
    fireEvent.click(screen.getByRole('checkbox', { name: 'Select alpha' }));
    fireEvent.click(screen.getByRole('button', { name: 'Delete selected' }));
    const dialog = screen.getByRole('dialog');
    const confirm = within(dialog).getByRole('button', { name: 'Delete selected' });
    expect(confirm).toBeDisabled();
    fireEvent.change(within(dialog).getByLabelText('Type 1 to confirm'), { target: { value: '1' } });
    expect(confirm).toBeEnabled();
  });

  it('draws no checkboxes when the caller may not delete', () => {
    render(<DataTable columns={columns} items={rows} bulkDelete={bulkFor({ enabled: false })} />);
    expect(screen.queryAllByRole('checkbox')).toHaveLength(0);
  });

  it('clears the selection when the page changes', () => {
    const { rerender } = render(
      <TableFrame columns={columns} items={rows} totalRecords={60} pageNumber={1} pageSize={25} bulkDelete={bulkFor()} autoRefresh={false} />,
    );
    fireEvent.click(screen.getByRole('checkbox', { name: 'Select alpha' }));
    expect(screen.getByText('1 selected')).toBeInTheDocument();

    rerender(<TableFrame columns={columns} items={rows} totalRecords={60} pageNumber={2} pageSize={25} bulkDelete={bulkFor()} autoRefresh={false} />);
    expect(screen.queryByText('1 selected')).not.toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: 'Select alpha' })).not.toBeChecked();
  });

  it('clears the selection when the filter or sort key changes', () => {
    const { rerender } = render(
      <TableFrame columns={columns} items={rows} totalRecords={3} pageNumber={1} pageSize={25} selectionKey="NameAscending" bulkDelete={bulkFor()} autoRefresh={false} />,
    );
    fireEvent.click(screen.getByRole('checkbox', { name: 'Select beta' }));
    rerender(
      <TableFrame columns={columns} items={rows} totalRecords={3} pageNumber={1} pageSize={25} selectionKey="NameDescending" bulkDelete={bulkFor()} autoRefresh={false} />,
    );
    expect(screen.getByRole('checkbox', { name: 'Select beta' })).not.toBeChecked();
  });
});

describe('runBulk', () => {
  it('runs at most four at once and reports each outcome in order', async () => {
    let inFlight = 0;
    let peak = 0;
    const items = Array.from({ length: 10 }, (_, index) => index);
    const progress = vi.fn();
    const result = await runBulk(
      items,
      async (item) => {
        inFlight += 1;
        peak = Math.max(peak, inFlight);
        await new Promise((resolve) => setTimeout(resolve, 2));
        inFlight -= 1;
        if (item % 3 === 0) throw new Error(`no ${item}`);
      },
      { onProgress: progress },
    );

    expect(peak).toBe(4);
    expect(result.succeeded).toEqual([1, 2, 4, 5, 7, 8]);
    expect(result.failed.map((entry) => entry.item)).toEqual([0, 3, 6, 9]);
    expect(progress).toHaveBeenLastCalledWith(10, 10);
  });
});
