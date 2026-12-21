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

function createLineId() {
  return globalThis.crypto?.randomUUID?.() || `${Date.now()}-${Math.random().toString(36).slice(2)}`
}

function normalizeCartItem(item) {
  const normalized = {
    ...item,
    lineId: item.lineId || createLineId(),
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
          const isVeLuot = item.ticketCategory === 'VE_LUOT'
          const itemEntries = isVeLuot
            ? clampCount(item.requestedEntries, MAX_ENTRIES_PER_TICKET)
            : undefined
          const addedQuantity = clampCount(item.quantity, MAX_QUANTITY_PER_ITEM)

          const existing = state.items.find((i) =>
            isVeLuot
              ? i.id === item.id && i.ticketCategory === 'VE_LUOT' && (i.requestedEntries || 1) === itemEntries
              : i.id === item.id && i.ticketCategory !== 'VE_LUOT'
          )
          if (existing) {
            return {
              items: state.items.map((i) =>
                i.lineId === existing.lineId ? {
                  ...i,
                  quantity: Math.min(MAX_QUANTITY_PER_ITEM, i.quantity + addedQuantity),
                } : i
              ),
              isCartOpen: true
            }
          }

          const newItem = {
            ...item,
            lineId: createLineId(),
            quantity: addedQuantity,
            ...(itemEntries !== undefined ? { requestedEntries: itemEntries } : {})
          }
          return { items: [...state.items, newItem], isCartOpen: true }
        })
      },

      updateRequestedEntries: (lineId, entries) => {
        set((state) => ({
          items: state.items.map((i) => {
            if (i.lineId === lineId) {
              return { ...i, requestedEntries: clampCount(entries, MAX_ENTRIES_PER_TICKET) }
            }
            return i
          })
        }))
      },

      removeFromCart: (lineId) => {
        set((state) => ({ items: state.items.filter((i) => i.lineId !== lineId) }))
      },

      updateQuantity: (lineId, amount) => {
        set((state) => ({
          items: state.items.map((i) => {
            if (i.lineId === lineId) {
              const newQuantity = Math.min(MAX_QUANTITY_PER_ITEM, Math.max(1, i.quantity + amount))
              return { ...i, quantity: newQuantity }
            }
            return i
          })
        }))
      },

      clearCart: () => set({ items: [] }),

      removePurchasedItems: (purchasedItems) => set((state) => {
        const remaining = (purchasedItems || []).map((entry) => ({ ...entry }))
        return {
          items: state.items.flatMap((item) => {
            let quantity = item.quantity
            for (const entry of remaining) {
              if (quantity <= 0) break
              if (entry.ticketTypeId !== item.id || entry.quantity <= 0) continue
              const matchesEntries = item.ticketCategory !== 'VE_LUOT'
                || entry.customEntries == null
                || entry.customEntries === (item.requestedEntries || 1)
              if (!matchesEntries) continue
              const used = Math.min(quantity, entry.quantity)
              quantity -= used
              entry.quantity -= used
            }
            return quantity > 0 ? [{ ...item, quantity }] : []
          })
        }
      }),
      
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
