// What the pages do with a script. Without it everything can still be read: a screenshot opens as a file, the menu of the guides
// folds open, and the buttons to copy stay hidden. The search of the guides has a file of its own, search.js.

// The menu of the guides stands open beside a guide when there is room for it (site.css hides the line that opens it then).
const menu = document.querySelector('[data-menu]')
if (menu) {
  const roomy = matchMedia('(width >= 64rem)')
  const fit = () => {
    menu.open = roomy.matches
  }
  roomy.addEventListener('change', fit)
  fit()
  // Only the menu scrolls: the guide itself has to start at its top.
  const current = menu.querySelector('[aria-current]')
  if (current && roomy.matches) menu.scrollTop = current.offsetTop - menu.clientHeight / 2
}

for (const button of document.querySelectorAll('[data-copy]')) {
  // Only over HTTPS and on localhost can a page write to the clipboard.
  if (!navigator.clipboard) break
  button.hidden = false
  const label = button.querySelector('span')
  button.addEventListener('click', async () => {
    const code = button.closest('.code').querySelector('pre').textContent
    try {
      await navigator.clipboard.writeText(code)
      label.textContent = 'Copied'
    } catch {
      label.textContent = 'Not copied'
    }
    setTimeout(() => (label.textContent = 'Copy'), 2000)
  })
}

// A screenshot opens large in place; the arrow keys go to the others of the page.
const shots = [...document.querySelectorAll('[data-shot]')]
if (shots.length > 0 && typeof HTMLDialogElement === 'function') {
  let at = 0
  const viewer = document.createElement('dialog')
  viewer.className = 'viewer'
  viewer.setAttribute('aria-label', 'Screenshot')
  const picture = document.createElement('img')
  const caption = document.createElement('p')
  const bar = document.createElement('div')
  bar.className = 'viewer-bar'
  const show = (next) => {
    at = (next + shots.length) % shots.length
    const image = shots[at].querySelector('img')
    // The one that is on the page: the light or the dark version.
    picture.src = image.currentSrc || shots[at].href
    picture.alt = image.alt
    caption.textContent = image.alt
  }
  const button = (text, act) => {
    const made = document.createElement('button')
    made.type = 'button'
    made.className = 'button'
    made.textContent = text
    made.addEventListener('click', act)
    bar.append(made)
  }
  if (shots.length > 1) {
    button('Previous', () => show(at - 1))
    button('Next', () => show(at + 1))
  }
  button('Close', () => viewer.close())
  viewer.append(bar, picture, caption)
  viewer.addEventListener('keydown', (event) => {
    if (event.key === 'ArrowLeft') show(at - 1)
    if (event.key === 'ArrowRight') show(at + 1)
  })
  viewer.addEventListener('close', () => shots[at].focus())
  picture.addEventListener('click', () => viewer.close())
  document.body.append(viewer)

  shots.forEach((shot, index) =>
    shot.addEventListener('click', (event) => {
      // A new tab or window, when that is asked for.
      if (event.ctrlKey || event.metaKey || event.shiftKey) return
      event.preventDefault()
      show(index)
      viewer.showModal()
    }),
  )
}
