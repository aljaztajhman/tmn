// Buttons that need the real app are switched off in this copy.
{const A=document.getElementById('app'),q=()=>A.querySelectorAll('button:not([data-a]):not([disabled])').forEach(b=>{b.disabled=true;b.title='Works in the real app'});
new MutationObserver(q).observe(A,{childList:true,subtree:true});q();
// The other pages are shown as pictures further down.
A.addEventListener('click',e=>{const b=e.target.closest('[data-a=tab]');if(!b||b.dataset.k=='programs')return;e.stopImmediatePropagation();document.getElementById(b.dataset.k).scrollIntoView({block:'start'})},true)}
