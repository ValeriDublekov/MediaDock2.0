import { fireEvent, render, screen } from '@testing-library/react'
import { expect, it, vi } from 'vitest'
import { requestJson } from '../../api/client'
import { AwardImportPanel } from './AwardImportPanel'

vi.mock('../../api/client', () => ({ requestJson: vi.fn() }))

it('requires a fresh preview after edits and never applies on file selection', async () => {
  const mock = vi.mocked(requestJson)
  const review = {
    source: 'oscar', edition: '2026/1', keys: [], issues: [], legacy: [], added: 1, updated: 0, unchanged: 0,
    databaseOnly: 0, conflicts: 0, sections: [{ label: 'Honor', changes: [], conflicts: [] }], approval: 'reviewed',
  }
  mock.mockResolvedValue(review)
  render(<AwardImportPanel />)
  fireEvent.click(screen.getByText('Award imports'))
  fireEvent.change(screen.getByLabelText('Ceremony JSON'), { target: { files: [{ size: 2, text: async () => '{}' }] } })
  const confirm = await screen.findByText('Confirm import') as HTMLButtonElement
  expect(mock).toHaveBeenCalledTimes(1)
  expect(mock).toHaveBeenCalledWith('/admin/award-imports/preview', expect.anything())
  fireEvent.change(screen.getByLabelText('Edition evidence'), { target: { value: 'Reviewed' } })
  expect(confirm.disabled).toBe(true)
  fireEvent.click(screen.getByText('Refresh preview'))
  await vi.waitFor(() => expect(confirm.disabled).toBe(false))
  fireEvent.click(confirm)
  await screen.findByText('Import committed.')
  expect(mock).toHaveBeenLastCalledWith('/admin/award-imports/apply', expect.objectContaining({ headers: { 'X-Award-Approval': 'reviewed' } }))
})