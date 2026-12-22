local Element = require('elements/Element')

-- FileHub: the volume as a horizontal slider in the control bar (uosc's own vertical one at the right edge is off,
-- `volume=none`). Controls.lua lays it out as `volume-bar` and hides it first when the bar is too narrow.

---@class VolumeBar : Element
local VolumeBar = class(Element)

---@param id string
---@param props ElementProps
function VolumeBar:new(id, props) return Class.new(self, id, props) --[[@as VolumeBar]] end
function VolumeBar:init(id, props)
	self.pressed = false
	Element.init(self, id, props)
end

-- FileHub's window takes the wheel itself, so it's told when the pointer is here: the wheel then changes the volume
-- even when it's set to seek.
function VolumeBar:on_mouse_enter() mp.set_property_native('user-data/filehub/over-volume', true) end
function VolumeBar:on_mouse_leave() mp.set_property_native('user-data/filehub/over-volume', false) end

function VolumeBar:set_volume(volume)
	volume = round(volume / options.volume_step) * options.volume_step
	-- changing the volume unmutes, as it would anywhere else
	if state.mute then mp.set_property_native('mute', false) end
	if state.volume ~= volume then mp.commandv('set', 'volume', clamp(0, volume, state.volume_max)) end
end

-- the handle's travel, inset so it stays inside the bar at both ends
function VolumeBar:track()
	local inset = round((self.by - self.ay) * 0.25)
	return self.ax + inset, self.bx - inset
end

function VolumeBar:set_from_cursor()
	local from, to = self:track()
	self:set_volume((cursor.x - from) / math.max(1, to - from) * state.volume_max)
end

function VolumeBar:on_global_mouse_move()
	if self.pressed then self:set_from_cursor() end
end

function VolumeBar:render()
	local visibility = self.pressed and 1 or self:get_visibility()
	if visibility <= 0 or type(state.volume_max) ~= 'number' or state.volume_max <= 0 then return end

	cursor:zone('primary_down', self, function()
		self.pressed = true
		self:set_from_cursor()
		cursor:once('primary_up', function() self.pressed = false end)
	end)

	local ass = assdraw.ass_new()
	local from, to = self:track()
	local height = self.by - self.ay
	local mid, half = self.ay + height / 2, math.max(2, round(height * 0.09))
	local at = from + (to - from) * clamp(0, (state.volume or 0) / state.volume_max, 1)
	local normal = from + (to - from) * math.min(1, 100 / state.volume_max)

	ass:rect(self.ax, self.ay, self.bx, self.by, {color = bg, radius = state.radius, opacity = visibility * config.opacity.controls})
	ass:rect(from, mid - half, to, mid + half, {color = bgt, radius = half, opacity = visibility * 0.3})
	ass:rect(from, mid - half, at, mid + half, {color = fg, radius = half, opacity = visibility * (state.mute and 0.4 or 1)})
	ass:rect(normal - 1, mid - half * 2, normal + 1, mid + half * 2, {color = bgt, opacity = visibility * 0.6})   -- 100%
	local knob = round(height * 0.2)
	ass:circle(at, mid, knob, {color = fg, opacity = visibility})
	if self.pressed or self.proximity_raw <= 0 then ass:tooltip(self, tostring(round(state.volume))) end

	return ass
end

return VolumeBar
