import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import { sendGeminiPrompt } from '../../api/client'
import { GeminiPromptView } from './GeminiPromptView'

vi.mock('../../api/client', () => ({ sendGeminiPrompt: vi.fn() }))

afterEach(() => { cleanup(); vi.resetAllMocks() })

it('sends the prompt unchanged and shows the response and provider metadata separately', async () => {
  vi.mocked(sendGeminiPrompt).mockResolvedValue({ text: '  answer\n', providerResponse: { usageMetadata: { totalTokenCount: 42 } } })
  render(<GeminiPromptView />)
  fireEvent.change(screen.getByLabelText('Prompt'), { target: { value: '  prompt\n' } })
  fireEvent.click(screen.getByRole('button', { name: 'Send prompt' }))
  await waitFor(() => expect(sendGeminiPrompt).toHaveBeenCalledWith('  prompt\n'))
  expect((await screen.findByLabelText('Response') as HTMLTextAreaElement).value).toBe('  answer\n')
  expect((screen.getByLabelText('Provider response and metadata') as HTMLTextAreaElement).value).toContain('"totalTokenCount": 42')
})

it('shows provider errors', async () => {
  vi.mocked(sendGeminiPrompt).mockRejectedValue(new Error('Quota exceeded'))
  render(<GeminiPromptView />)
  fireEvent.change(screen.getByLabelText('Prompt'), { target: { value: 'test' } })
  fireEvent.click(screen.getByRole('button', { name: 'Send prompt' }))
  expect((await screen.findByRole('alert')).textContent).toBe('Quota exceeded')
})