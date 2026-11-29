// @vitest-environment jsdom
import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import BookingSuccess from '../src/components/BookingSuccess.vue'
import type { Booking } from '../src/types/contracts'

const booking: Booking = {
  id: 1, masterId: 1, serviceId: 1, clientName: 'Тест', clientPhone: '0000000',
  date: '2030-12-05', startTime: '13:00', endTime: '14:00', status: 0, createdAtUtc: '2030-12-01T00:00:00Z',
}
const token = 'A'.repeat(43)
const link = 'https://t.me/slotly_test_bot?start=' + token

describe('Telegram на странице подтверждения', () => {
  it('показывает добровольную ссылку, открываемую без referrer', () => {
    const wrapper = mount(BookingSuccess, {
      props: { booking: { ...booking, telegramLink: link }, master: null, service: null, zone: 'Asia/Barnaul' },
    })
    const anchor = wrapper.get('a')
    expect(anchor.attributes('href')).toBe(link)
    expect(anchor.attributes('target')).toBe('_blank')
    expect(anchor.attributes('rel')).toBe('noopener noreferrer')
    expect(wrapper.text()).toContain('добровольное')
    wrapper.unmount()
  })

  it.each([undefined, 'https://t.me.example/slotly_test_bot?start=' + token])(
    'скрывает кнопку при отключённой интеграции или постороннем URL', (telegramLink) => {
      const wrapper = mount(BookingSuccess, {
        props: { booking: telegramLink === undefined ? booking : { ...booking, telegramLink }, master: null, service: null, zone: 'Asia/Barnaul' },
      })
      expect(wrapper.find('a').exists()).toBe(false)
      expect(wrapper.get('button').text()).toBe('Записаться ещё')
      wrapper.unmount()
    },
  )
})
