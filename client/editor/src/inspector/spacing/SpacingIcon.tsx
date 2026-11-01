/** 路径直接取自同版本 WordPress 的 sides、link 与 link-off 图标。 */
const SIDES = {
  top: "m16.5 6h-9v-1.5h9z",
  bottom: "m16.5 19.5h-9v-1.5h9z",
  left: "m4.5 16.5v-9h1.5v9z",
  right: "m18 16.5v-9h1.5v9z",
  vertical: "m7.5 6h9v-1.5h-9z m7.5 19.5h9v-1.5h-9z",
  horizontal: "m4.5 7.5v9h1.5v-9z m18 7.5v9h1.5v-9z",
  link: "M10 17.389H8.444A5.194 5.194 0 1 1 8.444 7H10v1.5H8.444a3.694 3.694 0 0 0 0 7.389H10v1.5ZM14 7h1.556a5.194 5.194 0 0 1 0 10.39H14v-1.5h1.556a3.694 3.694 0 0 0 0-7.39H14V7Zm-4.5 6h5v-1.5h-5V13Z",
  unlink:
    "M17.031 4.703 15.576 4l-1.56 3H14v.03l-2.324 4.47H9.5V13h1.396l-1.502 2.889h-.95a3.694 3.694 0 0 1 0-7.389H10V7H8.444a5.194 5.194 0 1 0 0 10.389h.17L7.5 19.53l1.416.719L15.049 8.5h.507a3.694 3.694 0 0 1 0 7.39H14v1.5h1.556a5.194 5.194 0 0 0 .273-10.383l1.202-2.304Z",
};

export function SpacingIcon({ name }: { readonly name: keyof typeof SIDES }) {
  return (
    <svg width="24" height="24" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
      {name !== "link" && name !== "unlink" && (
        <path
          class="npe-spacing-icon-base"
          d="m7.5 6h9v-1.5h-9zm0 13.5h9v-1.5h-9zm-3-3h1.5v-9h-1.5zm13.5-9v9h1.5v-9z"
        />
      )}
      <path d={SIDES[name]} />
    </svg>
  );
}
