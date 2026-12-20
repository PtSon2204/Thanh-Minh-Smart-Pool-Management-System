import { create } from 'zustand'
import { persist, createJSONStorage } from 'zustand/middleware'

export const MAX_ENTRIES_PER_TICKET = 60
export const MAX_QUANTITY_PER_ITEM = 60
export const MAX_ORDER_AMOUNT = 500_000_000

export function clampCount(value, max) {
  if (value === '' || value === null || value === undefined) return 1
  const parsed = Number.parseInt(value, 10)
  if (!Number.isFinite(parsed) || parsed < 1) return 1
  return Math.min(parsed, max)
}

function normalizeCartItem(item) {
  const normalized = {
    ...item,
    quantity: clampCount(item.quantity, MAX_QUANTITY_PER_ITEM),
  }
  if (item.ticketCategory === 'VE_LUOT') {
    normalized.requestedEntries = clampCount(item.requestedEntries, MAX_ENTRIES_PER_TICKET)
  }
  return normalized
}

export const useCartStore = create(
  persist(
    (set) => ({
      items: [],
      isCartOpen: false,

      addToCart: (item) => {
        set((state) => {
          const itemEntries = item.ticketCategory === 'VE_LUOT'
            ? clampCount(item.requestedEntries, MAX_ENTRIES_PER_TICKET)
            : undefined
          const addedQuantity = clampCount(item.quantity, MAX_QUANTITY_PER_ITEM)

          const existing = state.items.find((i) => i.id === item.id)
          if (existing) {
            return {
              items: state.items.map((i) =>
                i.id === item.id ? { 
                  ...i, 
                  quantity: Math.min(MAX_QUANTITY_PER_ITEM, i.quantity + addedQuantity),
                  ...(itemEntries !== undefined ? { requestedEntries: itemEntries } : {})
                } : i
              ),
              isCartOpen: true
            }
          }

          const newItem = {
            ...item,
            quantity: addedQuantity,
            ...(itemEntries !== undefined ? { requestedEntries: itemEntries } : {})
          }
          return { items: [...state.items, newItem], isCartOpen: true }
        })
      },

      updateRequestedEntries: (id, entries) => {
        set((state) => ({
          items: state.items.map((i) => {
            if (i.id === id) {
              return { ...i, requestedEntries: clampCount(entries, MAX_ENTRIES_PER_TICKET) }
            }
            return i
          })
        }))
      },

      removeFromCart: (id) => {
        set((state) => ({ items: state.items.filter((i) => i.id !== id) }))
      },

      updateQuantity: (id, amount) => {
        set((state) => ({
          items: state.items.map((i) => {
            if (i.id === id) {
              const newQuantity = Math.min(MAX_QUANTITY_PER_ITEM, Math.max(1, i.quantity + amount))
              return { ...i, quantity: newQuantity }
            }
            return i
          })
        }))
      },

      clearCart: () => set({ items: [] }),

      removePurchasedItems: (purchasedItems) => set((state) => ({
        items: state.items.flatMap((item) => {
          const purchased = purchasedItems.filter((entry) => entry.ticketTypeId === item.id)
            .reduce((sum, entry) => sum + entry.quantity, 0)
          const quantity = item.quantity - purchased
          return quantity > 0 ? [{ ...item, quantity }] : []
        })
      })),
      
      toggleCart: () => set((state) => ({ isCartOpen: !state.isCartOpen })),
      
      closeCart: () => set({ isCartOpen: false })
    }),
    {
      name: 'thanh-minh-cart',
      storage: createJSONStorage(() => sessionStorage),
      partialize: (state) => ({ items: state.items }),
      merge: (persistedState, currentState) => ({
        ...currentState,
        ...persistedState,
        items: Array.isArray(persistedState?.items)
          ? persistedState.items.map(normalizeCartItem)
          : currentState.items,
      }),
    }
  )
)
